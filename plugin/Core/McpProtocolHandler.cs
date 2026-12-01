using System;
using System.Collections.Concurrent;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Models.JsonRPC;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.Tools;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Core
{
    /// <summary>
    /// Standard MCP (Model Context Protocol 2024-11-05 / 2025-03-26) JSON-RPC 2.0 processor
    /// with backward compatibility for direct RevitMCPCommandSet JSON-RPC calls.
    /// </summary>
    public sealed class McpProtocolHandler
    {
        public const string DefaultProtocolVersion = "2024-11-05";
        private static readonly string[] SupportedProtocolVersions = new[] { "2025-03-26", "2024-11-05" };

        private readonly Func<string, JObject, string, CancellationToken, object> _executeCommand;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _inFlight =
            new ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.Ordinal);

        public McpProtocolHandler(Func<string, JObject, string, CancellationToken, object> executeCommand)
        {
            _executeCommand = executeCommand ?? throw new ArgumentNullException(nameof(executeCommand));
        }

        public bool IsInitialized { get; private set; }
        public string NegotiatedProtocolVersion { get; private set; } = DefaultProtocolVersion;

        /// <summary>
        /// Processes a JSON-RPC 2.0 request. Returns null for notifications that require no response.
        /// </summary>
        public string ProcessMessage(string rawJson)
        {
            if (TrialGuard.IsExpired(out string trialReason))
            {
                return BuildError(null, JsonRPCErrorCodes.InternalError, "Trial expired: " + trialReason);
            }

            JObject req;
            try
            {
                req = JObject.Parse(rawJson);
            }
            catch (JsonException)
            {
                return BuildError(null, JsonRPCErrorCodes.ParseError, "Invalid JSON.");
            }

            string method = req["method"]?.ToString();
            JToken idToken = req["id"];
            bool isNotification = idToken == null || idToken.Type == JTokenType.Null;
            string idStr = isNotification ? null : idToken.ToString();
            JObject @params = req["params"] as JObject ?? new JObject();

            if (string.IsNullOrWhiteSpace(method))
            {
                return BuildError(idToken, JsonRPCErrorCodes.InvalidRequest, "Missing 'method'.");
            }

            if (string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
            {
                IsInitialized = true;
                return null;
            }

            if (string.Equals(method, "notifications/cancelled", StringComparison.Ordinal))
            {
                string targetId = @params["requestId"]?.ToString();
                if (!string.IsNullOrEmpty(targetId) && _inFlight.TryGetValue(targetId, out var cts))
                {
                    cts.Cancel();
                }
                return null;
            }

            if (string.Equals(method, "initialize", StringComparison.Ordinal))
            {
                string clientVersion = @params["protocolVersion"]?.ToString();
                NegotiatedProtocolVersion = Array.Exists(SupportedProtocolVersions, v => v == clientVersion)
                    ? clientVersion
                    : DefaultProtocolVersion;
                IsInitialized = true;

                var result = new JObject
                {
                    ["protocolVersion"] = NegotiatedProtocolVersion,
                    ["capabilities"] = new JObject
                    {
                        ["tools"] = new JObject { ["listChanged"] = false }
                    },
                    ["serverInfo"] = new JObject
                    {
                        ["name"] = "itqan-revit-mcp",
                        ["version"] = "2.0.0"
                    }
                };
                return BuildResult(idToken, result);
            }

            if (string.Equals(method, "ping", StringComparison.Ordinal))
            {
                return BuildResult(idToken, new JObject());
            }

            if (string.Equals(method, "tools/list", StringComparison.Ordinal))
            {
                var tools = new JArray();
                foreach (var t in RevitToolCatalog.All)
                {
                    tools.Add(new JObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["inputSchema"] = t.ToJsonSchemaObject(forGemini: false)
                    });
                }
                return BuildResult(idToken, new JObject { ["tools"] = tools });
            }

            if (string.Equals(method, "tools/call", StringComparison.Ordinal))
            {
                string toolName = @params["name"]?.ToString();
                JObject toolArgs = @params["arguments"] as JObject ?? new JObject();
                return ExecuteToolWrapped(idToken, idStr, toolName, toolArgs, mcpFormat: true);
            }

            // Backward-compatible direct tool invocation (method == toolName)
            if (RevitToolCatalog.TryGet(method, out _))
            {
                return ExecuteToolWrapped(idToken, idStr, method, @params, mcpFormat: false);
            }

            return BuildError(idToken, JsonRPCErrorCodes.MethodNotFound, $"Method '{method}' not found.");
        }

        private string ExecuteToolWrapped(JToken idToken, string idStr, string toolName, JObject toolArgs, bool mcpFormat)
        {
            if (!RevitToolCatalog.TryGet(toolName, out var toolDef))
            {
                return BuildError(idToken, JsonRPCErrorCodes.MethodNotFound, $"Tool '{toolName}' is not registered.");
            }

            JObject normalized = ParameterParser.NormalizeAndValidate(toolArgs, toolDef, out string valErr);
            if (normalized == null)
            {
                return BuildError(idToken, JsonRPCErrorCodes.InvalidParams, valErr);
            }

            string trackingId = idStr ?? Guid.NewGuid().ToString("N");
            var cts = new CancellationTokenSource();
            _inFlight[trackingId] = cts;

            try
            {
                cts.Token.ThrowIfCancellationRequested();
                object result = _executeCommand(toolDef.Name, normalized, trackingId, cts.Token);

                if (!mcpFormat)
                {
                    return BuildResult(idToken, result is JToken jt ? jt : JToken.FromObject(result ?? new { }));
                }

                string text = result is string s ? s : JsonConvert.SerializeObject(result, Formatting.Indented);
                return BuildResult(idToken, new JObject
                {
                    ["content"] = new JArray
                    {
                        new JObject
                        {
                            ["type"] = "text",
                            ["text"] = text
                        }
                    },
                    ["isError"] = false
                });
            }
            catch (OperationCanceledException)
            {
                return BuildError(idToken, -32800, "Request cancelled.");
            }
            catch (Exception ex)
            {
                StructuredLogger.Error("MCPProtocol", $"Tool '{toolName}' failed", ex);
                if (mcpFormat)
                {
                    return BuildResult(idToken, new JObject
                    {
                        ["content"] = new JArray
                        {
                            new JObject
                            {
                                ["type"] = "text",
                                ["text"] = "Error: " + ex.Message
                            }
                        },
                        ["isError"] = true
                    });
                }
                return BuildError(idToken, JsonRPCErrorCodes.InternalError, ex.Message);
            }
            finally
            {
                _inFlight.TryRemove(trackingId, out _);
                cts.Dispose();
            }
        }

        private static string BuildResult(JToken id, JToken result)
        {
            var resp = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id ?? JValue.CreateNull(),
                ["result"] = result ?? new JObject()
            };
            return resp.ToString(Formatting.None);
        }

        private static string BuildError(JToken id, int code, string message)
        {
            var resp = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id ?? JValue.CreateNull(),
                ["error"] = new JObject
                {
                    ["code"] = code,
                    ["message"] = message ?? "Unknown error"
                }
            };
            return resp.ToString(Formatting.None);
        }
    }
}

