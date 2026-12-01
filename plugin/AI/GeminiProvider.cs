using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using revit_mcp_plugin.Tools;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.AI
{
    public sealed class GeminiProvider : IAIProvider
    {
        public const int MaxToolRounds = 12;
        private static readonly HttpClient SharedHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        private readonly List<JObject> _history = new List<JObject>();

        public string ProviderName => "Gemini";

        public void ClearHistory()
        {
            _history.Clear();
        }

        public async Task<ModelValidationResult> ValidateModelAsync(AiSettings settings, string apiKey, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                return new ModelValidationResult { IsValid = false, Message = "Gemini API Key is not configured." };

            string model = settings?.Model ?? "";
            if (string.IsNullOrWhiteSpace(model))
                return new ModelValidationResult { IsValid = false, Message = "No Gemini model selected." };

            try
            {
                string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}";
                string json = await HttpRetryHelper.SendWithRetryAsync(SharedHttp, () =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Add("x-goog-api-key", apiKey.Trim());
                    return req;
                }, cancellationToken).ConfigureAwait(false);

                var obj = JObject.Parse(json);
                var methods = obj["supportedGenerationMethods"] as JArray;
                bool supportsGenerate = false;
                if (methods != null)
                {
                    foreach (var m in methods)
                    {
                        if (string.Equals(m.ToString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                        {
                            supportsGenerate = true;
                            break;
                        }
                    }
                }

                if (!supportsGenerate)
                {
                    return new ModelValidationResult
                    {
                        IsValid = false,
                        Message = $"Model '{model}' does not support generateContent."
                    };
                }

                return new ModelValidationResult { IsValid = true, Message = $"Model '{model}' validated." };
            }
            catch (Exception ex)
            {
                return new ModelValidationResult
                {
                    IsValid = false,
                    Message = $"Model validation failed for '{model}': {StructuredLogger.RedactSecrets(ex.Message)}"
                };
            }
        }

        public async Task<string> SendMessageAsync(
            string userText,
            AiSettings settings,
            string apiKey,
            Func<AiToolCallRequest, CancellationToken, Task<object>> executeToolAsync,
            Action<string> onToolLog,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("Gemini API Key is not set. Click 'API Key' to configure your key.");

            string model = settings.Model;
            if (string.IsNullOrWhiteSpace(model))
                throw new InvalidOperationException("No Gemini model is selected.");

            _history.Add(new JObject
            {
                ["role"] = "user",
                ["parts"] = new JArray { new JObject { ["text"] = userText } }
            });
            int rollbackIndex = _history.Count - 1;

            try
            {
                var toolsPayload = new JArray
                {
                    new JObject
                    {
                        ["functionDeclarations"] = RevitToolCatalog.GetGeminiFunctionDeclarations()
                    }
                };

                var systemInstruction = new JObject
                {
                    ["parts"] = new JArray
                    {
                        new JObject { ["text"] = RevitToolCatalog.SystemPrompt }
                    }
                };

                string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent";

                for (int round = 0; round < MaxToolRounds; round++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var body = new JObject
                    {
                        ["systemInstruction"] = systemInstruction,
                        ["contents"] = new JArray(_history),
                        ["tools"] = toolsPayload
                    };
                    string bodyJson = body.ToString(Formatting.None);

                    string responseJson = await HttpRetryHelper.SendWithRetryAsync(SharedHttp, () =>
                    {
                        var req = new HttpRequestMessage(HttpMethod.Post, url);
                        req.Headers.Add("x-goog-api-key", apiKey.Trim());
                        req.Content = HttpRetryHelper.CreateJsonContent(bodyJson);
                        return req;
                    }, cancellationToken).ConfigureAwait(false);

                    var resp = JObject.Parse(responseJson);
                    var candidates = resp["candidates"] as JArray;
                    if (candidates == null || candidates.Count == 0)
                        throw new InvalidOperationException("Gemini returned no candidates.");

                    var content = candidates[0]?["content"] as JObject;
                    var parts = content?["parts"] as JArray;
                    if (content == null || parts == null)
                        throw new InvalidOperationException("Gemini candidate has no content parts.");

                    _history.Add(content);

                    var functionCalls = new List<JObject>();
                    var textReply = new StringBuilder();

                    foreach (var p in parts)
                    {
                        if (p is JObject part)
                        {
                            if (part["text"] != null && part["text"].Type != JTokenType.Null)
                                textReply.Append(part["text"].ToString());

                            if (part["functionCall"] is JObject fc)
                                functionCalls.Add(fc);
                        }
                    }

                    if (functionCalls.Count == 0)
                    {
                        return textReply.ToString();
                    }

                    var responseParts = new JArray();
                    int callSeq = 0;
                    foreach (var fc in functionCalls)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        callSeq++;
                        string fnName = fc["name"]?.ToString() ?? string.Empty;
                        var fnArgs = fc["args"] as JObject ?? new JObject();
                        string callId = $"gemini_r{round}_c{callSeq}_{fnName}";

                        onToolLog?.Invoke($"-> {fnName}({fnArgs.ToString(Formatting.None)})");

                        object toolResult;
                        try
                        {
                            toolResult = await executeToolAsync(new AiToolCallRequest
                            {
                                CallId = callId,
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

                        responseParts.Add(new JObject
                        {
                            ["functionResponse"] = new JObject
                            {
                                ["name"] = fnName,
                                ["response"] = JToken.FromObject(new { result = toolResult })
                            }
                        });
                    }

                    _history.Add(new JObject
                    {
                        ["role"] = "user",
                        ["parts"] = responseParts
                    });
                }

                return "Reached maximum tool-calling rounds (12).";
            }
            catch
            {
                // Roll back only AI conversation history; Revit execution records remain separate.
                if (_history.Count > rollbackIndex)
                {
                    _history.RemoveRange(rollbackIndex, _history.Count - rollbackIndex);
                }
                throw;
            }
        }
    }
}

