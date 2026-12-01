using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace revit_mcp_plugin.AI
{
    public sealed class AiToolCallRequest
    {
        public string CallId { get; set; }
        public string ToolName { get; set; }
        public JObject Arguments { get; set; }
    }

    public sealed class ModelValidationResult
    {
        public bool IsValid { get; set; }
        public string Message { get; set; }
    }

    public interface IAIProvider
    {
        string ProviderName { get; }
        void ClearHistory();
        Task<ModelValidationResult> ValidateModelAsync(AiSettings settings, string apiKey, CancellationToken cancellationToken);
        Task<string> SendMessageAsync(
            string userText,
            AiSettings settings,
            string apiKey,
            Func<AiToolCallRequest, CancellationToken, Task<object>> executeToolAsync,
            Action<string> onToolLog,
            CancellationToken cancellationToken);
    }
}

