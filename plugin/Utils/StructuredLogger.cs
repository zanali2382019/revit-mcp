using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace revit_mcp_plugin.Utils
{
    /// <summary>
    /// Thread-safe structured operational logger writing to %LocalAppData%\RevitMCP\Logs
    /// with automatic redaction of API keys, bearer tokens, and sensitive query parameters.
    /// </summary>
    public static class StructuredLogger
    {
        private static readonly object SyncLock = new object();
        private static readonly Regex BearerRegex = new Regex(@"(?i)(Bearer\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled);
        private static readonly Regex KeyParamRegex = new Regex(@"(?i)([?&](?:api_?key|key|token|secret)=)[^&\s""']+", RegexOptions.Compiled);
        private static readonly Regex HeaderKeyRegex = new Regex(@"(?i)((?:x-goog-api-key|authorization|api-key)\s*[:=]\s*)[^\s,;""']+", RegexOptions.Compiled);
        private static readonly Regex SkKeyRegex = new Regex(@"\b(sk-[A-Za-z0-9\-_]{10,}|AIza[0-9A-Za-z\-_]{20,}|gsk_[0-9A-Za-z\-_]{15,}|or-[0-9A-Za-z\-_]{15,})\b", RegexOptions.Compiled);

        public static string GetAppDataRoot()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Path.GetTempPath();
            }
            string root = Path.Combine(localAppData, "RevitMCP");
            Directory.CreateDirectory(root);
            return root;
        }

        public static string GetLogsDirectory()
        {
            string logsDir = Path.Combine(GetAppDataRoot(), "Logs");
            Directory.CreateDirectory(logsDir);
            return logsDir;
        }

        public static string GetCurrentLogFilePath()
        {
            return Path.Combine(GetLogsDirectory(), $"revit-mcp-{DateTime.UtcNow:yyyyMMdd}.log");
        }

        public static string RedactSecrets(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            string s = BearerRegex.Replace(input, "$1[REDACTED]");
            s = KeyParamRegex.Replace(s, "$1[REDACTED]");
            s = HeaderKeyRegex.Replace(s, "$1[REDACTED]");
            s = SkKeyRegex.Replace(s, "[REDACTED_KEY]");
            return s;
        }

        public static void Info(string category, string message) => Write("INFO", category, message);
        public static void Warn(string category, string message) => Write("WARN", category, message);
        public static void Error(string category, string message, Exception ex = null)
        {
            string full = ex == null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
            Write("ERROR", category, full);
        }

        public static void Write(string level, string category, string message)
        {
            try
            {
                string safeMessage = RedactSecrets(message ?? string.Empty)
                    .Replace("\r", " ")
                    .Replace("\n", " | ");
                string line = $"{DateTime.UtcNow:O} [{level}] [{category}] {safeMessage}";
                System.Diagnostics.Debug.WriteLine(line);

                lock (SyncLock)
                {
                    File.AppendAllText(GetCurrentLogFilePath(), line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // Never crash Revit due to logging failure
            }
        }
    }
}

