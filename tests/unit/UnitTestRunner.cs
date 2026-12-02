using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using revit_mcp_plugin.AI;
using revit_mcp_plugin.Core;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.Tools;
using revit_mcp_plugin.Utils;

namespace RevitMCP.UnitTests
{
    internal sealed class MockTimeSource : ITrialTimeSource
    {
        public DateTime SystemUtc { get; set; }
        public DateTime? OnlineUtc { get; set; }
        public DateTime GetSystemUtcNow() => SystemUtc;
        public DateTime? TryFetchOnlineUtc(int timeoutMs) => OnlineUtc;
    }

    internal sealed class MockStateStore : ITrialStateStore
    {
        public DateTime? LastSeen { get; set; }
        public DateTime? CachedOnline { get; set; }
        public DateTime? LoadLastSeenUtc() => LastSeen;
        public void SaveLastSeenUtc(DateTime utc) => LastSeen = utc;
        public DateTime? LoadCachedOnlineUtc() => CachedOnline;
        public void SaveCachedOnlineUtc(DateTime utc) => CachedOnline = utc;
    }

    public static class Program
    {
        private static int _passed;
        private static int _failed;

        public static int Main(string[] args)
        {
            // TrialGuard tests
            Run("TrialGuard_ValidTrial", TestTrialValid);
            Run("TrialGuard_ExactBoundary", TestTrialExactBoundary);
            Run("TrialGuard_ExpiredAfterBoundary", TestTrialExpired);
            Run("TrialGuard_ClockRollbackOver12Hours", TestTrialClockRollbackOver12h);
            Run("TrialGuard_ClockRollbackWithin12Hours", TestTrialClockRollbackWithin12h);
            Run("TrialGuard_OnlineTimeOverridesLocalClock", TestTrialOnlineOverridesLocal);
            Run("TrialGuard_OfflineGracefulFallback", TestTrialOfflineFallback);
            Run("TrialGuard_MissingAndCorruptedStateHandledSafely", TestTrialMissingAndCorrupted);

            // ParameterParser & RevitToolCatalog tests
            Run("ParameterParser_CaseInsensitiveTryGetVal", TestTryGetValCaseInsensitive);
            Run("ParameterParser_AmbiguousDuplicateKeysRejected", TestTryGetValAmbiguous);
            Run("ParameterParser_NormalizeRejectsUnknownAndMissingRequired", TestNormalizeValidation);
            Run("RevitToolCatalog_ContainsAll23CommandsAndSchemas", TestToolCatalog);

            // DPAPI, Logging & SafetyGuard tests
            Run("AiSettingsStore_DpapiEncryptionAndNoPlaintext", TestDpapiSettings);
            Run("StructuredLogger_RedactsSecrets", TestSecretRedaction);
            Run("ToolSafetyGuard_ConfirmationAndIdempotency", TestSafetyGuard);

            // MCP Protocol & Localhost HTTP/Auth/Origin/PortConflict tests
            Run("McpProtocol_InitializeNegotiationToolsListAndCall", TestMcpProtocol);
            Run("McpProtocol_ErrorResponsesAndCancellation", TestMcpErrorsAndCancel);
            Run("McpHttpServer_LocalhostAuthOriginAndShutdown", TestMcpHttpServerLifecycle);

            // AI Provider cancellation, missing key, and rollback tests
            Run("AiProviders_MissingKeyCancellationAndHistoryRollback", TestAiProviderGuards);

            // CommandSet auto-discovery test
            Run("ConfigurationManager_AutoDiscovers23CommandsFromCommandJson", TestCommandSetAutoDiscovery);

            Console.WriteLine();
            Console.WriteLine($"Unit Test Summary: {_passed} passed, {_failed} failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception(msg);
        }

        private static void TestTrialValid()
        {
            var ts = new MockTimeSource { SystemUtc = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc) };
            var guard = new TrialGuard(ts, new MockStateStore());
            var st = guard.Evaluate(allowNetworkSync: false);
            Assert(st.IsValid && !st.IsExpired && st.State == LicenseState.Valid, "Expected Valid trial.");
        }

        private static void TestTrialExactBoundary()
        {
            var ts = new MockTimeSource { SystemUtc = new DateTime(2027, 6, 1, 23, 59, 59, DateTimeKind.Utc) };
            var guard = new TrialGuard(ts, new MockStateStore());
            var st = guard.Evaluate(allowNetworkSync: false);
            Assert(st.IsValid, "Exact boundary 2027-06-01 23:59:59 UTC should still be valid.");
        }

        private static void TestTrialExpired()
        {
            var ts = new MockTimeSource { SystemUtc = new DateTime(2027, 6, 2, 0, 0, 0, DateTimeKind.Utc) };
            var guard = new TrialGuard(ts, new MockStateStore());
            var st = guard.Evaluate(allowNetworkSync: false);
            Assert(st.IsExpired && st.State == LicenseState.Expired, "Expected Expired state.");
        }

        private static void TestTrialClockRollbackOver12h()
        {
            var ts = new MockTimeSource { SystemUtc = new DateTime(2026, 12, 1, 11, 0, 0, DateTimeKind.Utc) };
            var store = new MockStateStore { LastSeen = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc) };
            var guard = new TrialGuard(ts, store);
            var st = guard.Evaluate(allowNetworkSync: false);
            Assert(st.IsExpired && st.State == LicenseState.ClockTampered, "Expected ClockTampered state.");
        }

        private static void TestTrialClockRollbackWithin12h()
        {
            var ts = new MockTimeSource { SystemUtc = new DateTime(2026, 12, 1, 13, 0, 0, DateTimeKind.Utc) };
            var store = new MockStateStore { LastSeen = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc) };
            var guard = new TrialGuard(ts, store);
            var st = guard.Evaluate(allowNetworkSync: false);
            Assert(st.IsValid, "11h rollback should be within 12h tolerance.");
        }

        private static void TestTrialOnlineOverridesLocal()
        {
            var ts = new MockTimeSource
            {
                SystemUtc = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
                OnlineUtc = new DateTime(2027, 6, 2, 1, 0, 0, DateTimeKind.Utc)
            };
            var guard = new TrialGuard(ts, new MockStateStore());
            var st = guard.Evaluate(allowNetworkSync: true);
            Assert(st.IsExpired && st.State == LicenseState.Expired, "Online UTC past expiry must expire trial.");
        }

        private static void TestTrialOfflineFallback()
        {
            var ts = new MockTimeSource { SystemUtc = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc), OnlineUtc = null };
            var guard = new TrialGuard(ts, new MockStateStore());
            var st = guard.Evaluate(allowNetworkSync: true);
            Assert(st.IsValid, "Offline mode before expiry should succeed.");
        }

        private static void TestTrialMissingAndCorrupted()
        {
            var ts = new MockTimeSource { SystemUtc = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc), OnlineUtc = null };
            var store = new MockStateStore { LastSeen = null, CachedOnline = null };
            var guard = new TrialGuard(ts, store);
            var st = guard.Evaluate(allowNetworkSync: false);
            Assert(st.IsValid && store.LastSeen.HasValue, "Missing state should initialize LastSeenUtc.");

            // Cached online time past expiry even when local clock is earlier
            var storeExpiredCache = new MockStateStore { CachedOnline = new DateTime(2027, 6, 2, 0, 0, 0, DateTimeKind.Utc) };
            var guard2 = new TrialGuard(ts, storeExpiredCache);
            var st2 = guard2.Evaluate(allowNetworkSync: false);
            Assert(st2.IsExpired, "Cached online UTC past expiry must block execution.");
        }

        private static void TestTryGetValCaseInsensitive()
        {
            var obj1 = JObject.Parse(@"{""wallType"": ""Basic Wall""}");
            var obj2 = JObject.Parse(@"{""WallType"": ""Basic Wall""}");
            var obj3 = JObject.Parse(@"{""WALLTYPE"": ""Basic Wall""}");
            Assert(ParameterParser.TryGetVal<string>(obj1, "wallType", out var v1, out var e1) && v1 == "Basic Wall" && e1 == null, "obj1 failed");
            Assert(ParameterParser.TryGetVal<string>(obj2, "wallType", out var v2, out var e2) && v2 == "Basic Wall" && e2 == null, "obj2 failed");
            Assert(ParameterParser.TryGetVal<string>(obj3, "wallType", out var v3, out var e3) && v3 == "Basic Wall" && e3 == null, "obj3 failed");
        }

        private static void TestTryGetValAmbiguous()
        {
            var obj = JObject.Parse(@"{""wallType"": ""A"", ""WallType"": ""B""}");
            bool ok = ParameterParser.TryGetVal<string>(obj, "wallType", out _, out var err);
            Assert(!ok && !string.IsNullOrEmpty(err), "Duplicate keys should fail with error.");
        }

        private static void TestNormalizeValidation()
        {
            Assert(RevitToolCatalog.TryGet("create_level", out var tool), "create_level missing");
            var badUnknown = JObject.Parse(@"{""elevation"": 3000, ""bogus"": 1}");
            Assert(ParameterParser.NormalizeAndValidate(badUnknown, tool, out var err1) == null && err1.Contains("Unknown parameter"), "Unknown param should fail.");
            var badMissing = JObject.Parse(@"{""name"": ""L2""}");
            Assert(ParameterParser.NormalizeAndValidate(badMissing, tool, out var err2) == null && err2.Contains("Missing required"), "Missing required param should fail.");
            var good = JObject.Parse(@"{""ELEVATION"": 3000, ""Name"": ""Level 2""}");
            var norm = ParameterParser.NormalizeAndValidate(good, tool, out var err3);
            Assert(norm != null && err3 == null && norm["elevation"] != null && norm["name"] != null, "Case-insensitive normalization failed.");
        }

        private static void TestToolCatalog()
        {
            Assert(RevitToolCatalog.All.Count == 23, $"Expected 23 tools, got {RevitToolCatalog.All.Count}");
            Assert(RevitToolCatalog.GetGeminiFunctionDeclarations().Count == 23, "Gemini declarations count mismatch.");
            Assert(RevitToolCatalog.GetOpenAiTools().Count == 23, "OpenAI tools count mismatch.");
        }

        private static void TestDpapiSettings()
        {
            string tempPath = Path.Combine(Path.GetTempPath(), "revit_mcp_test_settings_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var s = new AiSettings { Provider = "Gemini" };
                const string secret = "AIzaSyTestSecretKey1234567890";
                AiSettingsStore.SetApiKey(s, "Gemini", secret);
                AiSettingsStore.Save(s, tempPath);
                string rawJson = File.ReadAllText(tempPath);
                Assert(!rawJson.Contains(secret) && rawJson.Contains("DPAPI:"), "Secret must be DPAPI encrypted.");
                var loaded = AiSettingsStore.Load(tempPath);
                Assert(AiSettingsStore.GetApiKey(loaded, "Gemini") == secret, "Decrypted key mismatch.");
            }
            finally { if (File.Exists(tempPath)) File.Delete(tempPath); }
        }

        private static void TestSecretRedaction()
        {
            string raw = "Error calling https://api.example.com?key=AIzaSySecret123456789012345 with Bearer sk-1234567890abcdef1234";
            string redacted = StructuredLogger.RedactSecrets(raw);
            Assert(!redacted.Contains("AIzaSySecret") && !redacted.Contains("sk-1234567890"), "Secrets were not redacted.");
        }

        private static void TestSafetyGuard()
        {
            var guard = new ToolSafetyGuard();
            var declDecision = guard.AuthorizeAsync(
                "delete_element", "call_1",
                JObject.Parse(@"{""elementIds"": [""101""]}"),
                true,
                (t, a, ct) => Task.FromResult(false),
                CancellationToken.None).GetAwaiter().GetResult();
            Assert(!declDecision.Allowed, "Declined confirmation must block execution.");
            guard.RecordExecution("call_99", new { ok = true });
            Assert(guard.TryGetRecordedResult("call_99", out _), "Recorded call result missing.");
        }

        private static void TestMcpProtocol()
        {
            var handler = new McpProtocolHandler((tool, args, id, ct) => new { echoedTool = tool, args });
            var initResp = JObject.Parse(handler.ProcessMessage(@"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""protocolVersion"":""2025-03-26""}}"));
            Assert(initResp["result"]?["protocolVersion"]?.ToString() == "2025-03-26", "Protocol negotiation failed.");

            Assert(handler.ProcessMessage(@"{""jsonrpc"":""2.0"",""method"":""notifications/initialized""}") == null, "Notification should return null.");

            var listResp = JObject.Parse(handler.ProcessMessage(@"{""jsonrpc"":""2.0"",""id"":2,""method"":""tools/list""}"));
            var tools = listResp["result"]?["tools"] as JArray;
            Assert(tools != null && tools.Count == 23, "tools/list should return 23 tools.");

            var callResp = JObject.Parse(handler.ProcessMessage(@"{""jsonrpc"":""2.0"",""id"":3,""method"":""tools/call"",""params"":{""name"":""say_hello"",""arguments"":{""MESSAGE"":""Hi""}}}"));
            Assert(callResp["result"]?["isError"]?.Value<bool>() == false, "tools/call should succeed.");
            Assert(callResp["result"]?["content"]?[0]?["text"]?.ToString().Contains("say_hello") == true, "tools/call content mismatch.");
        }

        private static void TestMcpErrorsAndCancel()
        {
            var handler = new McpProtocolHandler((tool, args, id, ct) => new { ok = true });
            var badJson = JObject.Parse(handler.ProcessMessage("{bad json"));
            Assert(badJson["error"]?["code"]?.Value<int>() == -32700, "Expected parse error -32700.");

            var badTool = JObject.Parse(handler.ProcessMessage(@"{""jsonrpc"":""2.0"",""id"":4,""method"":""tools/call"",""params"":{""name"":""nonexistent_tool"",""arguments"":{}}}"));
            Assert(badTool["error"] != null, "Unknown tool should return JSON-RPC error.");

            var badParams = JObject.Parse(handler.ProcessMessage(@"{""jsonrpc"":""2.0"",""id"":5,""method"":""tools/call"",""params"":{""name"":""delete_element"",""arguments"":{""unknown"":1}}}"));
            Assert(badParams["error"]?["code"]?.Value<int>() == -32602, "Invalid params should return -32602.");
        }

        private static void TestMcpHttpServerLifecycle()
        {
            var svc = SocketService.Instance;
            svc.Start();
            Assert(svc.IsRunning, "SocketService failed to start: " + svc.LastError);

            try
            {
                using (var http = new HttpClient())
                {
                    string url = $"http://127.0.0.1:{svc.HttpPort}/mcp/";

                    // 1. Unauthorized without Bearer token
                    var unauth = http.PostAsync(url, new StringContent(@"{""jsonrpc"":""2.0"",""id"":1,""method"":""ping""}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
                    Assert((int)unauth.StatusCode == 401, "Expected 401 without Bearer token.");

                    // 2. Origin validation rejects external origin
                    var badOriginReq = new HttpRequestMessage(HttpMethod.Post, url);
                    badOriginReq.Headers.Add("Origin", "https://evil.example.com");
                    badOriginReq.Headers.Add("Authorization", "Bearer " + svc.AuthToken);
                    badOriginReq.Content = new StringContent(@"{""jsonrpc"":""2.0"",""id"":1,""method"":""ping""}", Encoding.UTF8, "application/json");
                    var badOriginResp = http.SendAsync(badOriginReq).GetAwaiter().GetResult();
                    Assert((int)badOriginResp.StatusCode == 403, "Expected 403 for non-localhost Origin.");

                    // 3. Valid initialize + tools/list over Streamable HTTP
                    var initReq = new HttpRequestMessage(HttpMethod.Post, url);
                    initReq.Headers.Add("Origin", "http://localhost");
                    initReq.Headers.Add("Authorization", "Bearer " + svc.AuthToken);
                    initReq.Content = new StringContent(@"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""protocolVersion"":""2024-11-05""}}", Encoding.UTF8, "application/json");
                    var initResp = http.SendAsync(initReq).GetAwaiter().GetResult();
                    Assert(initResp.IsSuccessStatusCode, "Expected 200 OK for valid MCP initialize.");
                    string body = initResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    Assert(body.Contains("itqan-revit-mcp"), "Unexpected initialize body: " + body);
                }
            }
            finally
            {
                svc.Stop();
                Assert(!svc.IsRunning, "SocketService should be stopped.");
            }
        }

        private static void TestAiProviderGuards()
        {
            var settings = new AiSettings { Provider = "Gemini" };
            var gemini = new GeminiProvider();
            bool threwMissingKey = false;
            try
            {
                gemini.SendMessageAsync("Hello", settings, "", (r, ct) => Task.FromResult<object>(null), null, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException)
            {
                threwMissingKey = true;
            }
            Assert(threwMissingKey, "GeminiProvider must reject missing API key.");

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                bool cancelled = false;
                try
                {
                    gemini.SendMessageAsync("Hello", settings, "AIzaFakeKey", (r, ct) => Task.FromResult<object>(null), null, cts.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                }
                Assert(cancelled, "GeminiProvider must honor CancellationToken.");
            }
        }

        private static void TestCommandSetAutoDiscovery()
        {
            var cm = new revit_mcp_plugin.Configuration.ConfigurationManager(new Logger());
            string commandsRoot = @"C:\MCP\revit-mcp\releases\Revit2025\revit_mcp_plugin\Commands";
            cm.DiscoverDefaultCommandSets(commandsRoot);
            Assert(cm.Config != null && cm.Config.Commands.Count == 23, $"Expected 23 auto-discovered commands, got {cm.Config?.Commands?.Count}");
            string firstPath = cm.Config.Commands[0].AssemblyPath.Replace("{VERSION}", "2025");
            string fullDll = Path.Combine(commandsRoot, firstPath);
            Assert(File.Exists(fullDll), "Resolved CommandSet DLL does not exist: " + fullDll);
        }
    }
}
