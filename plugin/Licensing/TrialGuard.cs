using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Licensing
{
    public enum LicenseState
    {
        Valid,
        Expired,
        ClockTampered
    }

    public sealed class TrialStatus
    {
        public bool IsValid => State == LicenseState.Valid;
        public bool IsExpired => State != LicenseState.Valid;
        public LicenseState State { get; set; }
        public DateTime ExpiryUtc { get; set; }
        public DateTime EffectiveUtc { get; set; }
        public DateTime? LastOnlineVerifiedUtc { get; set; }
        public string Reason { get; set; } = string.Empty;
        public int DaysRemaining => State == LicenseState.Valid
            ? Math.Max(0, (int)Math.Ceiling((ExpiryUtc - EffectiveUtc).TotalDays))
            : 0;
    }

    public interface ITrialStateStore
    {
        DateTime? LoadLastSeenUtc();
        void SaveLastSeenUtc(DateTime utc);
        DateTime? LoadCachedOnlineUtc();
        void SaveCachedOnlineUtc(DateTime utc);
    }

    public interface ITrialTimeSource
    {
        DateTime GetSystemUtcNow();
        DateTime? TryFetchOnlineUtc(int timeoutMs);
    }

    /// <summary>
    /// Future-extensible license verification contract.
    /// </summary>
    public interface ILicenseVerifier
    {
        TrialStatus Evaluate(bool allowNetworkSync = false);
    }

    internal sealed class RegistryDpapiTrialStateStore : ITrialStateStore
    {
        private const string RegSubKey = @"Software\Itqan\RevitMCP";
        private const string RegLastSeenName = "SyncState";
        private const string RegOnlineCacheName = "VerifiedSyncState";
        private static readonly byte[] LegacyStateMask = new byte[] { 0x49, 0x74, 0x71, 0x61, 0x6E, 0x32, 0x30, 0x32, 0x37 };
        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("ITQAN-RevitMCP-Trial-2027");

        public DateTime? LoadLastSeenUtc() => LoadProtectedTimestamp(RegLastSeenName, allowLegacyMigration: true);
        public void SaveLastSeenUtc(DateTime utc) => SaveProtectedTimestamp(RegLastSeenName, utc);
        public DateTime? LoadCachedOnlineUtc() => LoadProtectedTimestamp(RegOnlineCacheName, allowLegacyMigration: false);
        public void SaveCachedOnlineUtc(DateTime utc) => SaveProtectedTimestamp(RegOnlineCacheName, utc);

        private static DateTime? LoadProtectedTimestamp(string valueName, bool allowLegacyMigration)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegSubKey))
                {
                    if (key == null) return null;
                    string encoded = key.GetValue(valueName) as string;
                    if (string.IsNullOrEmpty(encoded)) return null;

                    if (encoded.StartsWith("DPAPI:", StringComparison.Ordinal))
                    {
                        byte[] cipher = Convert.FromBase64String(encoded.Substring(6));
                        byte[] plain = ProtectedData.Unprotect(cipher, DpapiEntropy, DataProtectionScope.CurrentUser);
                        string text = Encoding.UTF8.GetString(plain);
                        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks))
                        {
                            return new DateTime(ticks, DateTimeKind.Utc);
                        }
                        return null;
                    }

                    if (allowLegacyMigration)
                    {
                        byte[] data = Convert.FromBase64String(encoded);
                        for (int i = 0; i < data.Length; i++)
                        {
                            data[i] ^= LegacyStateMask[i % LegacyStateMask.Length];
                        }
                        string text = Encoding.UTF8.GetString(data);
                        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks))
                        {
                            var migrated = new DateTime(ticks, DateTimeKind.Utc);
                            SaveProtectedTimestamp(valueName, migrated);
                            return migrated;
                        }
                    }
                }
            }
            catch
            {
                // Corrupted or unreadable state is treated safely as absent
            }
            return null;
        }

        private static void SaveProtectedTimestamp(string valueName, DateTime utc)
        {
            try
            {
                string text = utc.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
                byte[] plain = Encoding.UTF8.GetBytes(text);
                byte[] cipher = ProtectedData.Protect(plain, DpapiEntropy, DataProtectionScope.CurrentUser);
                string encoded = "DPAPI:" + Convert.ToBase64String(cipher);

                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegSubKey))
                {
                    key?.SetValue(valueName, encoded, RegistryValueKind.String);
                }
            }
            catch
            {
                // Non-fatal if registry is locked
            }
        }
    }

    internal sealed class HttpTrialTimeSource : ITrialTimeSource
    {
        private static readonly string[] TimeEndpoints = new[]
        {
            "https://www.google.com/generate_204",
            "https://www.microsoft.com",
            "https://cloudflare.com"
        };

        public DateTime GetSystemUtcNow() => DateTime.UtcNow;

        public DateTime? TryFetchOnlineUtc(int timeoutMs)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }

            foreach (string url in TimeEndpoints)
            {
                try
                {
                    using (var handler = new HttpClientHandler { AllowAutoRedirect = true })
                    using (var client = new HttpClient(handler))
                    {
                        client.Timeout = TimeSpan.FromMilliseconds(Math.Min(2500, Math.Max(500, timeoutMs)));
                        using (var cts = new CancellationTokenSource(client.Timeout))
                        {
                            using (var headReq = new HttpRequestMessage(HttpMethod.Head, url))
                            {
                                var resp = client.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult();
                                if (resp.StatusCode == HttpStatusCode.MethodNotAllowed)
                                {
                                    resp.Dispose();
                                    using (var getReq = new HttpRequestMessage(HttpMethod.Get, url))
                                    {
                                        resp = client.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult();
                                    }
                                }

                                using (resp)
                                {
                                    if (resp.Headers.Date.HasValue)
                                    {
                                        return resp.Headers.Date.Value.UtcDateTime;
                                    }
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // Try next endpoint or fall back gracefully to offline/cached time
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Enforces the fixed 6-month commercial trial period ending 2027-06-01 23:59:59 UTC.
    /// Note: Local registry/DPAPI enforcement deters casual tampering but cannot provide absolute
    /// cryptographic DRM without a future remote/signed license server.
    /// </summary>
    public sealed class TrialGuard : ILicenseVerifier
    {
        public static readonly DateTime FixedExpiryUtc = new DateTime(2027, 6, 1, 23, 59, 59, DateTimeKind.Utc);
        public static readonly TimeSpan ClockRollbackTolerance = TimeSpan.FromHours(12);

        private static readonly Lazy<TrialGuard> DefaultInstance =
            new Lazy<TrialGuard>(() => new TrialGuard(new HttpTrialTimeSource(), new RegistryDpapiTrialStateStore()));

        private readonly ITrialTimeSource _timeSource;
        private readonly ITrialStateStore _stateStore;
        private readonly object _evalLock = new object();
        private TrialStatus _cachedStatus;
        private int _backgroundSyncStarted;

        public static TrialGuard Instance => DefaultInstance.Value;

        public TrialGuard(ITrialTimeSource timeSource, ITrialStateStore stateStore)
        {
            _timeSource = timeSource ?? throw new ArgumentNullException(nameof(timeSource));
            _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        }

        /// <summary>
        /// Triggers non-blocking background HTTPS time verification so Revit startup is never delayed.
        /// </summary>
        public void StartBackgroundVerification()
        {
            if (Interlocked.Exchange(ref _backgroundSyncStarted, 1) == 1)
                return;

            Task.Run(() =>
            {
                try
                {
                    Evaluate(allowNetworkSync: true, forceRefresh: true);
                }
                catch (Exception ex)
                {
                    StructuredLogger.Warn("TrialGuard", "Background time verification failed: " + ex.Message);
                }
            });
        }

        public TrialStatus Evaluate(bool allowNetworkSync = false) => Evaluate(allowNetworkSync, forceRefresh: false);

        public TrialStatus Evaluate(bool allowNetworkSync, bool forceRefresh)
        {
            lock (_evalLock)
            {
                if (!forceRefresh && _cachedStatus != null)
                {
                    return _cachedStatus;
                }

                DateTime nowUtc = _timeSource.GetSystemUtcNow().ToUniversalTime();
                DateTime? onlineUtc = allowNetworkSync ? _timeSource.TryFetchOnlineUtc(2500) : null;
                DateTime? cachedOnlineUtc = _stateStore.LoadCachedOnlineUtc();
                DateTime? lastSeenUtc = _stateStore.LoadLastSeenUtc();

                if (onlineUtc.HasValue)
                {
                    if (!cachedOnlineUtc.HasValue || onlineUtc.Value > cachedOnlineUtc.Value)
                    {
                        _stateStore.SaveCachedOnlineUtc(onlineUtc.Value);
                        cachedOnlineUtc = onlineUtc.Value;
                    }
                }

                if (onlineUtc.HasValue && onlineUtc.Value > FixedExpiryUtc)
                {
                    _stateStore.SaveLastSeenUtc(onlineUtc.Value);
                    _cachedStatus = new TrialStatus
                    {
                        State = LicenseState.Expired,
                        ExpiryUtc = FixedExpiryUtc,
                        EffectiveUtc = onlineUtc.Value,
                        LastOnlineVerifiedUtc = cachedOnlineUtc,
                        Reason = "Trial period expired on 2027-06-01 23:59:59 UTC. / انتهت الفترة التجريبية المجانية (6 أشهر) بتاريخ 2027-06-01."
                    };
                    StructuredLogger.Warn("TrialGuard", "Trial expired (verified online UTC).");
                    return _cachedStatus;
                }

                // Detect backward clock tampering (> 12 hours behind last seen or cached online time)
                DateTime? referenceUtc = lastSeenUtc;
                if (cachedOnlineUtc.HasValue && (!referenceUtc.HasValue || cachedOnlineUtc.Value > referenceUtc.Value))
                {
                    referenceUtc = cachedOnlineUtc.Value;
                }

                if (referenceUtc.HasValue && nowUtc + ClockRollbackTolerance < referenceUtc.Value)
                {
                    _cachedStatus = new TrialStatus
                    {
                        State = LicenseState.ClockTampered,
                        ExpiryUtc = FixedExpiryUtc,
                        EffectiveUtc = referenceUtc.Value,
                        LastOnlineVerifiedUtc = cachedOnlineUtc,
                        Reason = "System clock rollback detected (>12 hours). / تم اكتشاف تعديل في تاريخ النظام."
                    };
                    StructuredLogger.Warn("TrialGuard", "Clock tampering detected.");
                    return _cachedStatus;
                }

                DateTime effectiveUtc = nowUtc;
                if (onlineUtc.HasValue && onlineUtc.Value > effectiveUtc)
                    effectiveUtc = onlineUtc.Value;
                if (cachedOnlineUtc.HasValue && cachedOnlineUtc.Value > effectiveUtc)
                    effectiveUtc = cachedOnlineUtc.Value;
                if (lastSeenUtc.HasValue && lastSeenUtc.Value > effectiveUtc)
                    effectiveUtc = lastSeenUtc.Value;

                _stateStore.SaveLastSeenUtc(effectiveUtc);

                if (effectiveUtc > FixedExpiryUtc)
                {
                    _cachedStatus = new TrialStatus
                    {
                        State = LicenseState.Expired,
                        ExpiryUtc = FixedExpiryUtc,
                        EffectiveUtc = effectiveUtc,
                        LastOnlineVerifiedUtc = cachedOnlineUtc,
                        Reason = "Trial period expired on 2027-06-01 23:59:59 UTC. / انتهت الفترة التجريبية المجانية (6 أشهر) بتاريخ 2027-06-01."
                    };
                    StructuredLogger.Warn("TrialGuard", "Trial expired.");
                }
                else
                {
                    _cachedStatus = new TrialStatus
                    {
                        State = LicenseState.Valid,
                        ExpiryUtc = FixedExpiryUtc,
                        EffectiveUtc = effectiveUtc,
                        LastOnlineVerifiedUtc = cachedOnlineUtc,
                        Reason = string.Empty
                    };
                }

                return _cachedStatus;
            }
        }

        public static bool IsExpired(out string reason)
        {
            var status = Instance.Evaluate(allowNetworkSync: false);
            reason = status.Reason;
            return status.IsExpired;
        }

        public static void ShowExpiredDialog()
        {
            var status = Instance.Evaluate(allowNetworkSync: false);

            string message =
                "انتهت صلاحية النسخة التجريبية لإضافة Revit AI & MCP.\n" +
                "The trial period for the Revit AI & MCP Add-In has expired.\n" +
                (string.IsNullOrEmpty(status.Reason) ? "" : status.Reason + "\n") +
                "\n" +
                "لتجديد الاشتراك أو الحصول على النسخة الكاملة، يرجى التواصل مع:\n" +
                "إتقان للخدمات الهندسية والاستشارات\n\n" +
                "• واتساب وتلجرام (اتصال):\n  \u200E+967776486621\n" +
                "• واتساب وتلجرام:\n  \u200E+967774650445\n" +
                "• البريد الإلكتروني:\n" +
                "  itqan.engineeringservices@gmail.com\n" +
                "  zanali2382019@gmail.com";

            MessageBox.Show(
                message,
                "انتهاء الفترة التجريبية — إتقان للخدمات الهندسية والاستشارات",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button1,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        }
    }
}
