using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.AI
{
    public sealed class ProviderInfo
    {
        public string Name { get; set; }
        public string BaseUrl { get; set; }
        public string DefaultModel { get; set; }
        public string[] Models { get; set; }
        public string KeyUrl { get; set; }
        public bool RequiresApiKey { get; set; } = true;
    }

    public static class ProviderRegistry
    {
        public static readonly ProviderInfo[] All = new[]
        {
            new ProviderInfo
            {
                Name = "Gemini",
                BaseUrl = "https://generativelanguage.googleapis.com/v1beta",
                DefaultModel = "gemini-3.8-flash",
                Models = new[] { "gemini-3.8-flash", "gemini-3.1-pro-preview", "gemini-3-flash-preview", "gemini-2.5-flash" },
                KeyUrl = "https://aistudio.google.com/apikey",
                RequiresApiKey = true
            },
            new ProviderInfo
            {
                Name = "Groq",
                BaseUrl = "https://api.groq.com/openai/v1/chat/completions",
                DefaultModel = "llama-3.3-70b-versatile",
                Models = new[] { "llama-3.3-70b-versatile", "qwen/qwen3-32b", "openai/gpt-oss-120b" },
                KeyUrl = "https://console.groq.com/keys",
                RequiresApiKey = true
            },
            new ProviderInfo
            {
                Name = "OpenRouter",
                BaseUrl = "https://openrouter.ai/api/v1/chat/completions",
                DefaultModel = "openai/gpt-4o-mini",
                Models = new[] { "openai/gpt-4o-mini", "anthropic/claude-3.7-sonnet", "meta-llama/llama-3.3-70b-instruct:free" },
                KeyUrl = "https://openrouter.ai/keys",
                RequiresApiKey = true
            },
            new ProviderInfo
            {
                Name = "DeepSeek",
                BaseUrl = "https://api.deepseek.com/v1/chat/completions",
                DefaultModel = "deepseek-chat",
                Models = new[] { "deepseek-chat", "deepseek-reasoner" },
                KeyUrl = "https://platform.deepseek.com/api_keys",
                RequiresApiKey = true
            },
            new ProviderInfo
            {
                Name = "OpenAI",
                BaseUrl = "https://api.openai.com/v1/chat/completions",
                DefaultModel = "gpt-4o-mini",
                Models = new[] { "gpt-4o-mini", "gpt-4o", "gpt-4.1-mini" },
                KeyUrl = "https://platform.openai.com/api-keys",
                RequiresApiKey = true
            },
            new ProviderInfo
            {
                Name = "Ollama",
                BaseUrl = "http://localhost:11434/v1/chat/completions",
                DefaultModel = "llama3.1",
                Models = new[] { "llama3.1", "qwen2.5", "mistral" },
                KeyUrl = "https://ollama.com",
                RequiresApiKey = false
            }
        };

        public static ProviderInfo Get(string name)
        {
            foreach (var p in All)
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return All[0];
        }
    }

    public sealed class AiSettings
    {
        [JsonProperty("provider")]
        public string Provider { get; set; } = "Gemini";

        [JsonProperty("encryptedApiKeys")]
        public Dictionary<string, string> EncryptedApiKeys { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("models")]
        public Dictionary<string, string> Models { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("confirmModifyingTools")]
        public bool ConfirmModifyingTools { get; set; } = true;

        [JsonProperty("persistConversationHistory")]
        public bool PersistConversationHistory { get; set; } = true;

        [JsonProperty("uiLanguage")]
        public string UiLanguage { get; set; } = "auto";

        [JsonIgnore]
        public string Model
        {
            get
            {
                if (Models != null && Models.TryGetValue(Provider, out string val) && !string.IsNullOrWhiteSpace(val))
                    return val.Trim();
                return ProviderRegistry.Get(Provider).DefaultModel;
            }
            set
            {
                Models ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Models[Provider] = (value ?? string.Empty).Trim();
            }
        }
    }

    public sealed class AiConversationEntry
    {
        [JsonProperty("timestampUtc")]
        public DateTime TimestampUtc { get; set; }

        [JsonProperty("role")]
        public string Role { get; set; }

        [JsonProperty("text")]
        public string Text { get; set; }
    }

    public static class AiSettingsStore
    {
        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("ITQAN-RevitMCP-Secrets-v1");

        public static string GetSettingsFilePath() => Path.Combine(StructuredLogger.GetAppDataRoot(), "settings.json");
        public static string GetHistoryFilePath() => Path.Combine(StructuredLogger.GetAppDataRoot(), "history.json");

        public static AiSettings Load(string customPath = null)
        {
            string path = customPath ?? GetSettingsFilePath();
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    var loaded = JsonConvert.DeserializeObject<AiSettings>(json);
                    if (loaded != null)
                    {
                        loaded.EncryptedApiKeys ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        loaded.Models ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        return loaded;
                    }
                }
            }
            catch (Exception ex)
            {
                StructuredLogger.Error("Settings", "Failed to load AI settings", ex);
            }
            return new AiSettings();
        }

        public static void Save(AiSettings settings, string customPath = null)
        {
            string path = customPath ?? GetSettingsFilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string json = JsonConvert.SerializeObject(settings, Formatting.Indented);
            File.WriteAllText(path, json, Encoding.UTF8);
        }

        public static void SetApiKey(AiSettings settings, string provider, string plainApiKey)
        {
            settings.EncryptedApiKeys ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(plainApiKey))
            {
                settings.EncryptedApiKeys.Remove(provider);
                return;
            }

            byte[] plain = Encoding.UTF8.GetBytes(plainApiKey.Trim());
            byte[] cipher = ProtectedData.Protect(plain, DpapiEntropy, DataProtectionScope.CurrentUser);
            settings.EncryptedApiKeys[provider] = "DPAPI:" + Convert.ToBase64String(cipher);
        }

        public static string GetApiKey(AiSettings settings, string provider = null)
        {
            string target = provider ?? settings?.Provider ?? "Gemini";
            if (settings?.EncryptedApiKeys == null) return string.Empty;
            if (!settings.EncryptedApiKeys.TryGetValue(target, out string stored) || string.IsNullOrWhiteSpace(stored))
                return string.Empty;

            if (!stored.StartsWith("DPAPI:", StringComparison.Ordinal))
                return string.Empty;

            try
            {
                byte[] cipher = Convert.FromBase64String(stored.Substring(6));
                byte[] plain = ProtectedData.Unprotect(cipher, DpapiEntropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                StructuredLogger.Warn("Settings", $"Could not decrypt API key for {target}.");
                return string.Empty;
            }
        }

        public static bool HasApiKey(AiSettings settings, string provider = null)
        {
            string target = provider ?? settings?.Provider ?? "Gemini";
            var info = ProviderRegistry.Get(target);
            if (!info.RequiresApiKey) return true;
            return !string.IsNullOrWhiteSpace(GetApiKey(settings, target));
        }

        public static List<AiConversationEntry> LoadHistory(string customPath = null)
        {
            string path = customPath ?? GetHistoryFilePath();
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    return JsonConvert.DeserializeObject<List<AiConversationEntry>>(json) ?? new List<AiConversationEntry>();
                }
            }
            catch { }
            return new List<AiConversationEntry>();
        }

        public static void SaveHistory(List<AiConversationEntry> entries, string customPath = null)
        {
            try
            {
                string path = customPath ?? GetHistoryFilePath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, JsonConvert.SerializeObject(entries, Formatting.Indented), Encoding.UTF8);
            }
            catch { }
        }
    }
}

