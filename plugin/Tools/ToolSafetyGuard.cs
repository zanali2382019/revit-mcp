using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Tools
{
    public sealed class ToolExecutionDecision
    {
        public bool Allowed { get; set; }
        public string DenialReason { get; set; }
        public JObject NormalizedArguments { get; set; }
        public RevitToolDefinition ToolDefinition { get; set; }
    }

    /// <summary>
    /// Enforces license checks, schema/parameter validation, safety confirmation for Levels 2-4,
    /// and idempotency by tool-call ID so committed Revit operations are never replayed.
    /// </summary>
    public sealed class ToolSafetyGuard
    {
        private readonly ConcurrentDictionary<string, object> _executedCallResults =
            new ConcurrentDictionary<string, object>(StringComparer.Ordinal);

        public delegate Task<bool> ConfirmationCallback(RevitToolDefinition tool, JObject normalizedArgs, CancellationToken ct);

        public async Task<ToolExecutionDecision> AuthorizeAsync(
            string toolName,
            string callId,
            JObject rawArgs,
            bool requireConfirmationForModifying,
            ConfirmationCallback confirmAsync,
            CancellationToken ct)
        {
            if (TrialGuard.IsExpired(out string trialReason))
            {
                return new ToolExecutionDecision
                {
                    Allowed = false,
                    DenialReason = "Trial expired: " + trialReason
                };
            }

            if (!RevitToolCatalog.TryGet(toolName, out var tool))
            {
                return new ToolExecutionDecision
                {
                    Allowed = false,
                    DenialReason = $"Unknown or unregistered tool '{toolName}'."
                };
            }

            JObject normalized = ParameterParser.NormalizeAndValidate(rawArgs, tool, out string validationError);
            if (normalized == null)
            {
                return new ToolExecutionDecision
                {
                    Allowed = false,
                    DenialReason = validationError,
                    ToolDefinition = tool
                };
            }

            if (tool.RequiresConfirmation && requireConfirmationForModifying)
            {
                if (confirmAsync == null)
                {
                    return new ToolExecutionDecision
                    {
                        Allowed = false,
                        DenialReason = $"Tool '{tool.Name}' (Safety Level {(int)tool.SafetyLevel}) requires user confirmation.",
                        ToolDefinition = tool
                    };
                }

                bool approved = await confirmAsync(tool, normalized, ct).ConfigureAwait(false);
                if (!approved)
                {
                    StructuredLogger.Info("SafetyGuard", $"User declined execution of '{tool.Name}' (Level {(int)tool.SafetyLevel}).");
                    return new ToolExecutionDecision
                    {
                        Allowed = false,
                        DenialReason = $"User declined execution of '{tool.Name}'.",
                        ToolDefinition = tool
                    };
                }
            }

            return new ToolExecutionDecision
            {
                Allowed = true,
                NormalizedArguments = normalized,
                ToolDefinition = tool
            };
        }

        public bool TryGetRecordedResult(string callId, out object result)
        {
            if (string.IsNullOrWhiteSpace(callId))
            {
                result = null;
                return false;
            }
            return _executedCallResults.TryGetValue(callId, out result);
        }

        public void RecordExecution(string callId, object result)
        {
            if (!string.IsNullOrWhiteSpace(callId))
            {
                _executedCallResults[callId] = result;
            }
        }

        public static string FormatSummary(RevitToolDefinition tool, JObject args)
        {
            string argsPreview = args == null || !args.HasValues
                ? "(no parameters)"
                : args.ToString(Formatting.Indented);
            if (argsPreview.Length > 800)
                argsPreview = argsPreview.Substring(0, 800) + "\n... (truncated)";

            return $"Tool: {tool.Name}\nSafety Level: {tool.SafetyLevel}\nDescription: {tool.Description}\n\nParameters:\n{argsPreview}";
        }
    }
}

