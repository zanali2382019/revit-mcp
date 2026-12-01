using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Interfaces;
using revit_mcp_plugin.Configuration;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.Tools;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Core
{
    /// <summary>
    /// Thread-safe Revit API execution coordinator.
    /// Marshals Revit API inspections onto the Revit API thread via ExternalEvent + TaskCompletionSource,
    /// and dispatches CommandSet commands from background worker threads with active-document validation.
    /// </summary>
    public sealed class RevitApiDispatcher : IExternalEventHandler
    {
        private sealed class QueuedWorkItem
        {
            public Func<UIApplication, object> Work { get; set; }
            public string ExpectedDocumentKey { get; set; }
            public TaskCompletionSource<object> Tcs { get; set; }
            public CancellationToken CancellationToken { get; set; }
        }

        private static readonly Lazy<RevitApiDispatcher> _instance = new Lazy<RevitApiDispatcher>(() => new RevitApiDispatcher());
        public static RevitApiDispatcher Instance => _instance.Value;

        private readonly ConcurrentQueue<QueuedWorkItem> _queue = new ConcurrentQueue<QueuedWorkItem>();
        private readonly object _initLock = new object();
        private UIApplication _uiApp;
        private ExternalEvent _externalEvent;
        private ICommandRegistry _commandRegistry;
        private ILogger _logger;
        private volatile bool _isInitialized;
        private volatile bool _isShuttingDown;

        private RevitApiDispatcher() { }

        public bool IsInitialized => _isInitialized;
        public ICommandRegistry CommandRegistry => _commandRegistry;

        /// <summary>
        /// Must be called on the Revit API / UI thread (e.g., from an IExternalCommand or OnStartup/Idling).
        /// </summary>
        public void Initialize(UIApplication uiApp)
        {
            if (uiApp == null) throw new ArgumentNullException(nameof(uiApp));

            lock (_initLock)
            {
                _uiApp = uiApp;
                if (_externalEvent == null)
                {
                    _externalEvent = ExternalEvent.Create(this);
                }

                if (_logger == null) _logger = new Logger();
                if (_commandRegistry == null) _commandRegistry = new RevitCommandRegistry();

                ExternalEventManager.Instance.Initialize(uiApp, _logger);

                var configManager = new ConfigurationManager(_logger);
                configManager.LoadConfiguration();
                var commandManager = new CommandManager(_commandRegistry, _logger, configManager, _uiApp);
                commandManager.LoadCommands();

                _isInitialized = true;
                _isShuttingDown = false;
                StructuredLogger.Info("Dispatcher", "RevitApiDispatcher initialized.");
            }
        }

        public static string GetDocumentKey(UIApplication uiApp)
        {
            var doc = uiApp?.ActiveUIDocument?.Document;
            if (doc == null) return string.Empty;
            return $"{doc.GetHashCode()}|{doc.Title}|{doc.PathName}";
        }

        public string CaptureActiveDocumentKey()
        {
            return GetDocumentKey(_uiApp);
        }

        public string GetActiveDocumentSummary()
        {
            var doc = _uiApp?.ActiveUIDocument?.Document;
            if (doc == null) return "No active document";
            string path = string.IsNullOrEmpty(doc.PathName) ? "(unsaved)" : doc.PathName;
            return $"{doc.Title} ({path})";
        }

        public string GetRevitVersionNumber()
        {
            return _uiApp?.Application?.VersionNumber ?? "Unknown";
        }

        public Task<object> DispatchOnRevitThreadAsync(
            Func<UIApplication, object> work,
            string expectedDocumentKey = null,
            CancellationToken cancellationToken = default)
        {
            if (_isShuttingDown)
                return Task.FromCanceled<object>(new CancellationToken(true));

            if (!_isInitialized || _externalEvent == null)
                return Task.FromException<object>(new InvalidOperationException("RevitApiDispatcher is not initialized."));

            var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            }

            _queue.Enqueue(new QueuedWorkItem
            {
                Work = work,
                ExpectedDocumentKey = expectedDocumentKey,
                Tcs = tcs,
                CancellationToken = cancellationToken
            });

            ExternalEventRequest req = _externalEvent.Raise();
            if (req == ExternalEventRequest.Denied)
            {
                tcs.TrySetException(new InvalidOperationException("Revit denied the ExternalEvent request."));
            }

            return tcs.Task;
        }

        public async Task<object> ExecuteCommandAsync(
            string commandName,
            string callId,
            JObject normalizedParams,
            string expectedDocumentKey,
            CancellationToken cancellationToken)
        {
            if (TrialGuard.IsExpired(out string trialReason))
                throw new InvalidOperationException("License expired: " + trialReason);

            if (!_isInitialized)
                throw new InvalidOperationException("Revit plugin is not initialized.");

            if (_isShuttingDown)
                throw new OperationCanceledException("Revit is shutting down.");

            // Verify active document context on the Revit API thread before executing
            await DispatchOnRevitThreadAsync(uiApp =>
            {
                var doc = uiApp?.ActiveUIDocument?.Document;
                if (doc == null)
                    throw new InvalidOperationException("No active Revit document is open.");

                if (!string.IsNullOrEmpty(expectedDocumentKey))
                {
                    string currentKey = GetDocumentKey(uiApp);
                    if (!string.Equals(expectedDocumentKey, currentKey, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Active Revit document changed or closed before execution. Aborting stale request.");
                    }
                }
                return true;
            }, expectedDocumentKey: null, cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!_commandRegistry.TryGetCommand(commandName, out var command))
                throw new InvalidOperationException($"Command '{commandName}' is not registered or failed to load.");

            // Run CommandSet command from a background thread so ExternalEventCommandBase.RaiseAndWaitForCompletion
            // does not block the Revit UI thread.
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                StructuredLogger.Info("ToolExec", $"Executing {commandName} (callId={callId})");
                object result = command.Execute(normalizedParams ?? new JObject(), callId ?? Guid.NewGuid().ToString("N"));
                StructuredLogger.Info("ToolExec", $"Completed {commandName} (callId={callId})");
                return result;
            }, cancellationToken).ConfigureAwait(false);
        }

        public void Execute(UIApplication app)
        {
            _uiApp = app;
            while (_queue.TryDequeue(out var item))
            {
                if (item.CancellationToken.IsCancellationRequested || _isShuttingDown)
                {
                    item.Tcs.TrySetCanceled();
                    continue;
                }

                try
                {
                    if (!string.IsNullOrEmpty(item.ExpectedDocumentKey))
                    {
                        string currentKey = GetDocumentKey(app);
                        if (!string.Equals(item.ExpectedDocumentKey, currentKey, StringComparison.Ordinal))
                        {
                            item.Tcs.TrySetException(new InvalidOperationException("Active Revit document changed or closed."));
                            continue;
                        }
                    }

                    object res = item.Work(app);
                    item.Tcs.TrySetResult(res);
                }
                catch (Exception ex)
                {
                    item.Tcs.TrySetException(ex);
                }
            }
        }

        public string GetName() => "ITQAN Revit MCP Dispatcher";

        public void Shutdown()
        {
            _isShuttingDown = true;
            while (_queue.TryDequeue(out var item))
            {
                item.Tcs.TrySetCanceled();
            }
            StructuredLogger.Info("Dispatcher", "RevitApiDispatcher shut down.");
        }
    }
}

