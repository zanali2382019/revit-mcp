using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.AI
{
    internal static class HttpRetryHelper
    {
        public const int MaxRetries = 3;
        private static readonly Random JitterRng = new Random();

        public static async Task<string> SendWithRetryAsync(
            HttpClient client,
            Func<HttpRequestMessage> requestFactory,
            CancellationToken cancellationToken)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }

            for (int attempt = 0; attempt <= MaxRetries; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                using (var req = requestFactory())
                using (var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                    if (resp.IsSuccessStatusCode)
                    {
                        return body;
                    }

                    int statusCode = (int)resp.StatusCode;
                    if ((statusCode == 429 || statusCode == 503) && attempt < MaxRetries)
                    {
                        TimeSpan delay = ComputeRetryDelay(resp, attempt);
                        StructuredLogger.Warn("AI-HTTP", $"HTTP {statusCode} received; retrying in {delay.TotalMilliseconds:0}ms (attempt {attempt + 1}/{MaxRetries}).");
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    string safeBody = StructuredLogger.RedactSecrets(body);
                    if (safeBody.Length > 500) safeBody = safeBody.Substring(0, 500) + "...";
                    throw new HttpRequestException($"HTTP {statusCode} ({resp.ReasonPhrase}): {safeBody}");
                }
            }

            throw new HttpRequestException("Exceeded maximum retry attempts.");
        }

        private static TimeSpan ComputeRetryDelay(HttpResponseMessage resp, int attempt)
        {
            if (resp.Headers.RetryAfter != null)
            {
                if (resp.Headers.RetryAfter.Delta.HasValue)
                {
                    var delta = resp.Headers.RetryAfter.Delta.Value;
                    if (delta > TimeSpan.Zero)
                        return delta > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delta;
                }
                else if (resp.Headers.RetryAfter.Date.HasValue)
                {
                    var delta = resp.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow;
                    if (delta > TimeSpan.Zero)
                        return delta > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delta;
                }
            }

            int baseMs = (int)Math.Pow(2, attempt) * 1000;
            int jitterMs;
            lock (JitterRng)
            {
                jitterMs = JitterRng.Next(100, 900);
            }
            return TimeSpan.FromMilliseconds(Math.Min(30000, baseMs + jitterMs));
        }

        public static StringContent CreateJsonContent(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }
    }
}

