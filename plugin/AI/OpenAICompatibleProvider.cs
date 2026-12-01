using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using revit_mcp_plugin.Tools;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.AI
{
    public sealed class OpenAICompatibleProvider : IAIProvider
    {
        public const int MaxToolRounds = 12;
        private static readonly HttpClient SharedHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        private readonly List<JObject> _messages = new List<JObject>();

        public string ProviderName { get; }

        public OpenAICompatibleProvider(string providerName)
        {
            ProviderName = providerName;
        }

        public void ClearHistory()
        {
            _messages.Clear();
        }

        public async Task<ModelValidationResult> ValidateModelAsync(AiSettings settings, string apiKey, CancellationToken cancellationToken)
        {
            var provider = ProviderRegistry.Get(ProviderName);
            if (provider.RequiresApiKey && string.IsNullOrWhiteSpace(apiKey))
                return new ModelValidationResult { IsValid = false, Message = $"{provider.Name} API Key is not configured." };

            string model = settings?.Model ?? "";
            if (string.IsNullOrWhiteSpace(model))
                return new ModelValidationResult { IsValid = false, Message = $"No model selected for {provider.Name}." };

            // Ollama local tags check
            if (string.Equals(provider.Name, "Ollama", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string json = await HttpRetryHelper.SendWithRetryAsync(SharedHttp, () =>
                        new HttpRequestMessage(HttpMethod.Get, "http://localhost:11434/api/tags"), cancellationToken).ConfigureAwait(false);
                    var tags = JObject.Parse(json)["models"] as JArray;
                    if (tags != null)
                    {
                        foreach (var t in tags)
                        {
                            string name = t["name"]?.ToString() ?? "";
                            if (string.Equals(name, model, StringComparison.OrdinalIgnoreCase) ||
                                name.StartsWith(model + ":", StringComparison.OrdinalIgnoreCase))
                            {
                                return new ModelValidationResult { IsValid = true, Message = $"Ollama model '{model}' is available." };
                            }
                        }
                    }
                    return new ModelValidationResult { IsValid = false, Message = $"Ollama model '{model}' not found locally." };
                }
                catch (Exception ex)
                {
                    return new ModelValidationResult { IsValid = false, Message = $"Ollama unreachable: {ex.Message}" };
                }
            }

            return new ModelValidationResult { IsValid = true, Message = $"{provider.Name} model '{model}' configured." };
        }

        public async Task<string> SendMessageAsync(
            string userText,
            AiSettings settings,
            string apiKey,
            Func<AiToolCallRequest, CancellationToken, Task<object>> executeToolAsync,
            Action<string> onToolLog,
            CancellationToken cancellationToken)
        {
            var provider = ProviderRegistry.Get(ProviderName);
            if (provider.RequiresApiKey && string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException($"{provider.Name} API Key is not set. Click 'API Key' to configure your key.");

            string model = settings.Model;
            if (string.IsNullOrWhiteSpace(model))
                throw new InvalidOperationException($"No model is selected for {provider.Name}.");

            if (_messages.Count == 0)
            {
                _messages.Add(new JObject
                {
                    ["role"] = "system",
                    ["content"] = RevitToolCatalog.SystemPrompt
                });
            }

            _messages.Add(new JObject
            {
                ["role"] = "user",
                ["content"] = userText
            });
            int rollbackIndex = _messages.Count - 1;

            try
            {
                var tools = RevitToolCatalog.GetOpenAiTools();

                for (int round = 0; round < MaxToolRounds; round++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var body = new JObject
                    {
                        ["model"] = model,
                        ["messages"] = new JArray(_messages),
                        ["tools"] = tools,
                        ["tool_choice"] = "auto"
                    };
                    string bodyJson = body.ToString(Formatting.None);

                    string responseJson = await HttpRetryHelper.SendWithRetryAsync(SharedHttp, () =>
                    {
                        var req = new HttpRequestMessage(HttpMethod.Post, provider.BaseUrl);
                        if (!string.IsNullOrWhiteSpace(apiKey))
                            req.Headers.Add("Authorization", "Bearer " + apiKey.Trim());
                        if (string.Equals(provider.Name, "OpenRouter", StringComparison.OrdinalIgnoreCase))
                        {
                            req.Headers.TryAddWithoutValidation("HTTP-Referer", "https://itqan-engineering.local");
                            req.Headers.TryAddWithoutValidation("X-Title", "ITQAN Revit AI & MCP");
                        }
                        req.Content = HttpRetryHelper.CreateJsonContent(bodyJson);
                        return req;
                    }, cancellationToken).ConfigureAwait(false);

                    var resp = JObject.Parse(responseJson);
                    var choices = resp["choices"] as JArray;
                    if (choices == null || choices.Count == 0)
                        throw new InvalidOperationException($"{provider.Name} returned no choices.");

                    var assistantMsg = choices[0]?["message"] as JObject;
                    if (assistantMsg == null)
                        throw new InvalidOperationException($"{provider.Name} returned an empty message.");

                    _messages.Add(assistantMsg);

                    var toolCalls = assistantMsg["tool_calls"] as JArray;
                    if (toolCalls == null || toolCalls.Count == 0)
                    {
                        return assistantMsg["content"]?.ToString() ?? string.Empty;
                    }

                    foreach (var tcToken in toolCalls)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!(tcToken is JObject tc)) continue;

                        string tcId = tc["id"]?.ToString() ?? Guid.NewGuid().ToString("N");
                        var fn = tc["function"] as JObject;
                        string fnName = fn?["name"]?.ToString() ?? string.Empty;
                        string argsRaw = fn?["arguments"]?.ToString() ?? "{}";

                        JObject fnArgs;
                        try
                        {
                            fnArgs = string.IsNullOrWhiteSpace(argsRaw) ? new JObject() : JObject.Parse(argsRaw);
                        }
                        catch
                        {
                            fnArgs = new JObject();
                        }

                        onToolLog?.Invoke($"-> {fnName}({argsRaw})");

                        object toolResult;
                        try
                        {
                            toolResult = await executeToolAsync(new AiToolCallRequest
                            {
                                CallId = tcId,
                                ToolName = fnName,
                                Arguments = fnArgs
                            }, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            toolResult = new { error = (ex.InnerException ?? ex).Message };
                        }

                        onToolLog?.Invoke($"<- {fnName} completed.");

                        _messages.Add(new JObject
                        {
                            ["role"] = "tool",
                            ["tool_call_id"] = tcId,
                            ["content"] = JsonConvert.SerializeObject(toolResult)
                        });
                    }
                }

                return "Reached maximum tool-calling rounds (12).";
            }
            catch
            {
                if (_messages.Count > rollbackIndex)
                {
                    _messages.RemoveRange(rollbackIndex, _messages.Count - rollbackIndex);
                }
                throw;
            }
        }
    }
}

