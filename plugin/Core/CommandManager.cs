using Autodesk.Revit.UI;
using RevitMCPSDK.API.Interfaces;
using RevitMCPSDK.API.Utils;
using revit_mcp_plugin.Configuration;
using revit_mcp_plugin.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace revit_mcp_plugin.Core
{
    public class CommandManager
    {
        private readonly ICommandRegistry _commandRegistry;
        private readonly ILogger _logger;
        private readonly ConfigurationManager _configManager;
        private readonly UIApplication _uiApplication;
        private readonly RevitVersionAdapter _versionAdapter;
        private readonly Dictionary<string, Assembly> _loadedAssemblies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        public CommandManager(
            ICommandRegistry commandRegistry,
            ILogger logger,
            ConfigurationManager configManager,
            UIApplication uiApplication)
        {
            _commandRegistry = commandRegistry;
            _logger = logger;
            _configManager = configManager;
            _uiApplication = uiApplication;
            _versionAdapter = new RevitVersionAdapter(_uiApplication.Application);
        }

        public void LoadCommands()
        {
            _logger.Info("Start loading commands.");
            string currentVersion = _versionAdapter.GetRevitVersion();
            _logger.Info("Current Revit version: {0}", currentVersion);

            if (_configManager?.Config?.Commands == null)
            {
                _logger.Warning("No command configurations found.");
                return;
            }

            foreach (var commandConfig in _configManager.Config.Commands)
            {
                try
                {
                    if (!commandConfig.Enabled)
                        continue;

                    if (commandConfig.SupportedRevitVersions != null &&
                        commandConfig.SupportedRevitVersions.Length > 0 &&
                        !_versionAdapter.IsVersionSupported(commandConfig.SupportedRevitVersions))
                    {
                        continue;
                    }

                    string resolvedPath = commandConfig.AssemblyPath.Contains("{VERSION}")
                        ? commandConfig.AssemblyPath.Replace("{VERSION}", currentVersion)
                        : commandConfig.AssemblyPath;

                    LoadCommandFromAssembly(commandConfig.CommandName, resolvedPath);
                }
                catch (Exception ex)
                {
                    _logger.Error("Failed to load command {0}: {1}", commandConfig.CommandName, ex.Message);
                }
            }

            _logger.Info("Command loading complete.");
        }

        private void LoadCommandFromAssembly(string expectedCommandName, string configuredAssemblyPath)
        {
            string assemblyPath = configuredAssemblyPath;
            if (!Path.IsPathRooted(assemblyPath))
            {
                string baseDir = PathManager.GetCommandsDirectoryPath();
                assemblyPath = Path.Combine(baseDir, assemblyPath);
            }

            if (!File.Exists(assemblyPath))
            {
                _logger.Error("Command assembly does not exist: {0}", assemblyPath);
                return;
            }

            if (!_loadedAssemblies.TryGetValue(assemblyPath, out Assembly assembly))
            {
                assembly = Assembly.LoadFrom(assemblyPath);
                _loadedAssemblies[assemblyPath] = assembly;
            }

            foreach (Type type in assembly.GetTypes())
            {
                if (!typeof(IRevitCommand).IsAssignableFrom(type) || type.IsInterface || type.IsAbstract)
                    continue;

                try
                {
                    IRevitCommand command;
                    if (typeof(IRevitCommandInitializable).IsAssignableFrom(type))
                    {
                        command = (IRevitCommand)Activator.CreateInstance(type);
                        ((IRevitCommandInitializable)command).Initialize(_uiApplication);
                    }
                    else
                    {
                        var constructor = type.GetConstructor(new[] { typeof(UIApplication) });
                        command = constructor != null
                            ? (IRevitCommand)constructor.Invoke(new object[] { _uiApplication })
                            : (IRevitCommand)Activator.CreateInstance(type);
                    }

                    if (string.Equals(command.CommandName, expectedCommandName, StringComparison.OrdinalIgnoreCase))
                    {
                        _commandRegistry.RegisterCommand(command);
                        _logger.Info("Registered command [{0}] from {1}", command.CommandName, Path.GetFileName(assemblyPath));
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error("Failed to create command instance [{0}]: {1}", type.FullName, ex.Message);
                }
            }

            _logger.Warning("Command [{0}] not found in {1}", expectedCommandName, assemblyPath);
        }
    }
}
