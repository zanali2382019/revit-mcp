using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using revit_mcp_plugin.AI;
using revit_mcp_plugin.Core;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.UI
{
    public sealed class StatusForm : Form
    {
        public StatusForm()
        {
            Text = "ITQAN Revit MCP — System Status";
            Size = new Size(640, 480);
            MinimumSize = new Size(560, 400);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(245, 247, 250);
            Font = new Font("Segoe UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 52,
                BackColor = Color.FromArgb(20, 42, 76),
                Padding = new Padding(16, 10, 16, 10)
            };
            header.Controls.Add(new Label
            {
                Text = "ITQAN Revit AI & MCP — Diagnostics & Status",
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            });

            var box = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White,
                Font = new Font("Consolas", 9.5f),
                BorderStyle = BorderStyle.FixedSingle
            };

            var dispatcher = RevitApiDispatcher.Instance;
            var trial = TrialGuard.Instance.Evaluate(allowNetworkSync: false);
            var settings = AiSettingsStore.Load();
            var provider = ProviderRegistry.Get(settings.Provider);
            bool hasKey = AiSettingsStore.HasApiKey(settings, provider.Name);
            string pluginVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "2.0.0.0";
            string mcpStatus = SocketService.Instance.IsRunning
                ? $"Running on 127.0.0.1:{SocketService.Instance.Port}"
                : (string.IsNullOrEmpty(SocketService.Instance.LastError) ? "Stopped" : $"Stopped ({SocketService.Instance.LastError})");

            box.Text = string.Join(Environment.NewLine, new[]
            {
                "=== REVIT ENVIRONMENT ===",
                $"Active Document    : {dispatcher.GetActiveDocumentSummary()}",
                $"Revit Version      : {dispatcher.GetRevitVersionNumber()}",
                $"Plugin Version     : {pluginVersion}",
                $"Dispatcher Status  : {(dispatcher.IsInitialized ? "Initialized (Ready)" : "Not Initialized")}",
                $"Registered Tools   : {Tools.RevitToolCatalog.All.Count} (CommandSet)",
                "",
                "=== AI PROVIDER CONFIGURATION ===",
                $"Selected Provider  : {provider.Name}",
                $"Selected Model     : {settings.Model}",
                $"API Key Configured : {(provider.RequiresApiKey ? (hasKey ? "Yes (DPAPI Encrypted)" : "No") : "Not Required (Local)")}",
                $"Safety Confirmation: {(settings.ConfirmModifyingTools ? "Enabled (Levels 2-4)" : "Disabled")}",
                "",
                "=== LICENSE / TRIAL STATUS ===",
                $"State              : {trial.State}",
                $"Fixed Expiry (UTC) : {trial.ExpiryUtc:yyyy-MM-dd HH:mm:ss} UTC",
                $"Days Remaining     : {trial.DaysRemaining}",
                $"Online Verified    : {(trial.LastOnlineVerifiedUtc.HasValue ? trial.LastOnlineVerifiedUtc.Value.ToString("yyyy-MM-dd HH:mm:ss") + " UTC" : "Offline / Cached")}",
                string.IsNullOrEmpty(trial.Reason) ? "" : $"Details            : {trial.Reason}",
                "",
                "=== LOCAL MCP SERVER ===",
                $"Server Status      : {mcpStatus}",
                "",
                "=== DIAGNOSTICS ===",
                $"Settings File      : {AiSettingsStore.GetSettingsFilePath()}",
                $"Logs Directory     : {StructuredLogger.GetLogsDirectory()}",
                $"Current Log File   : {StructuredLogger.GetCurrentLogFilePath()}"
            });

            var footer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                Padding = new Padding(12, 8, 12, 8),
                BackColor = Color.FromArgb(236, 240, 245)
            };

            var btnOpenLogs = new Button
            {
                Text = "Open Logs Folder",
                Width = 140,
                Height = 30,
                Dock = DockStyle.Left,
                FlatStyle = FlatStyle.Flat
            };
            btnOpenLogs.Click += (s, e) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", StructuredLogger.GetLogsDirectory()) { UseShellExecute = true });
                }
                catch { }
            };

            var btnClose = new Button
            {
                Text = "Close",
                Width = 100,
                Height = 30,
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                DialogResult = DialogResult.OK
            };

            footer.Controls.Add(btnOpenLogs);
            footer.Controls.Add(btnClose);

            var bodyPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
            bodyPanel.Controls.Add(box);

            Controls.Add(bodyPanel);
            Controls.Add(footer);
            Controls.Add(header);
            AcceptButton = btnClose;
        }
    }
}

