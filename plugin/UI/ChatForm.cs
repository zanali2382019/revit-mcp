using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using revit_mcp_plugin.AI;
using revit_mcp_plugin.Core;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.Tools;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.UI
{
    public sealed class ChatForm : Form
    {
        private readonly ComboBox _providerBox;
        private readonly ComboBox _modelBox;
        private readonly Button _btnValidateModel;
        private readonly Button _btnKey;
        private readonly CheckBox _chkConfirmTools;
        private readonly Button _btnClear;
        private readonly RichTextBox _chatBox;
        private readonly TextBox _inputBox;
        private readonly Button _btnSend;
        private readonly Button _btnCancel;
        private readonly Label _statusLabel;
        private readonly ToolSafetyGuard _safetyGuard = new ToolSafetyGuard();

        private AiSettings _settings;
        private IAIProvider _activeProvider;
        private CancellationTokenSource _activeCts;
        private readonly List<AiConversationEntry> _persistedHistory = new List<AiConversationEntry>();

        public ChatForm()
        {
            Text = "ITQAN Revit AI & MCP Assistant";
            Size = new Size(800, 680);
            MinimumSize = new Size(640, 500);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(245, 247, 250);
            Font = new Font("Segoe UI", 9.5f);

            _settings = AiSettingsStore.Load();
            _activeProvider = CreateProvider(_settings.Provider);

            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 52,
                BackColor = Color.FromArgb(20, 42, 76),
                Padding = new Padding(10, 10, 10, 8)
            };

            var lblProvider = new Label
            {
                Text = "Provider:",
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(12, 16)
            };
            _providerBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(78, 12),
                Width = 110
            };
            foreach (var p in ProviderRegistry.All)
                _providerBox.Items.Add(p.Name);

            var lblModel = new Label
            {
                Text = "Model:",
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(198, 16)
            };
            _modelBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDown,
                Location = new Point(248, 12),
                Width = 195
            };

            _btnValidateModel = new Button
            {
                Text = "Check",
                Location = new Point(450, 11),
                Width = 62,
                Height = 27,
                BackColor = Color.FromArgb(52, 92, 150),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            _btnValidateModel.FlatAppearance.BorderSize = 0;

            _btnKey = new Button
            {
                Text = "API Key",
                Location = new Point(518, 11),
                Width = 76,
                Height = 27,
                BackColor = Color.FromArgb(46, 125, 91),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            _btnKey.FlatAppearance.BorderSize = 0;

            _chkConfirmTools = new CheckBox
            {
                Text = "Confirm Edits",
                Checked = _settings.ConfirmModifyingTools,
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(602, 15)
            };

            _btnClear = new Button
            {
                Text = "Clear",
                Location = new Point(712, 11),
                Width = 60,
                Height = 27,
                BackColor = Color.FromArgb(72, 85, 105),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _btnClear.FlatAppearance.BorderSize = 0;

            topBar.Controls.AddRange(new Control[]
            {
                lblProvider, _providerBox, lblModel, _modelBox,
                _btnValidateModel, _btnKey, _chkConfirmTools, _btnClear
            });

            _chatBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Color.White,
                Font = new Font("Segoe UI", 10f),
                Padding = new Padding(12),
                DetectUrls = true
            };

            var bottomPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 112,
                Padding = new Padding(12, 8, 12, 8),
                BackColor = Color.FromArgb(236, 240, 245)
            };

            _inputBox = new TextBox
            {
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Location = new Point(12, 10),
                Size = new Size(650, 62),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Segoe UI", 10f)
            };

            _btnSend = new Button
            {
                Text = "Send",
                Location = new Point(674, 10),
                Size = new Size(100, 30),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(20, 92, 175),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                FlatStyle = FlatStyle.Flat
            };
            _btnSend.FlatAppearance.BorderSize = 0;

            _btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(674, 44),
                Size = new Size(100, 28),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(180, 58, 58),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Enabled = false
            };
            _btnCancel.FlatAppearance.BorderSize = 0;

            _statusLabel = new Label
            {
                Text = "Ready",
                Location = new Point(12, 80),
                Size = new Size(760, 22),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = Color.FromArgb(80, 90, 105)
            };

            bottomPanel.Controls.AddRange(new Control[] { _inputBox, _btnSend, _btnCancel, _statusLabel });

            var chatContainer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 6) };
            chatContainer.Controls.Add(_chatBox);

            Controls.Add(chatContainer);
            Controls.Add(bottomPanel);
            Controls.Add(topBar);

            LoadProvidersIntoUi();

            _providerBox.SelectedIndexChanged += (s, e) => OnProviderChanged();
            _modelBox.TextChanged += (s, e) => SaveModelSelection();
            _chkConfirmTools.CheckedChanged += (s, e) =>
            {
                _settings.ConfirmModifyingTools = _chkConfirmTools.Checked;
                AiSettingsStore.Save(_settings);
            };
            _btnValidateModel.Click += async (s, e) => await ValidateSelectedModelAsync();
            _btnKey.Click += (s, e) => PromptForApiKey();
            _btnClear.Click += (s, e) => ClearConversation();
            _btnSend.Click += async (s, e) => await SendCurrentMessageAsync();
            _btnCancel.Click += (s, e) => _activeCts?.Cancel();
            _inputBox.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    await SendCurrentMessageAsync();
                }
            };

            LoadPersistedHistory();
            AppendWelcomeMessage();
        }

        private static IAIProvider CreateProvider(string providerName)
        {
            return string.Equals(providerName, "Gemini", StringComparison.OrdinalIgnoreCase)
                ? (IAIProvider)new GeminiProvider()
                : new OpenAICompatibleProvider(providerName);
        }

        private void LoadProvidersIntoUi()
        {
            int idx = 0;
            for (int i = 0; i < ProviderRegistry.All.Length; i++)
            {
                if (string.Equals(ProviderRegistry.All[i].Name, _settings.Provider, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            _providerBox.SelectedIndex = idx;
            PopulateModelsForCurrentProvider();
        }

        private void PopulateModelsForCurrentProvider()
        {
            var info = ProviderRegistry.Get(_settings.Provider);
            _modelBox.Items.Clear();
            foreach (string m in info.Models)
                _modelBox.Items.Add(m);

            string currentModel = _settings.Model;
            if (!string.IsNullOrWhiteSpace(currentModel) && !_modelBox.Items.Contains(currentModel))
                _modelBox.Items.Insert(0, currentModel);

            _modelBox.Text = currentModel;
            _btnKey.Text = info.RequiresApiKey ? "API Key" : "Local";
            _btnKey.Enabled = info.RequiresApiKey;
        }

        private void OnProviderChanged()
        {
            string selected = _providerBox.SelectedItem?.ToString() ?? "Gemini";
            if (!string.Equals(_settings.Provider, selected, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Provider = selected;
                AiSettingsStore.Save(_settings);
                _activeProvider = CreateProvider(selected);
            }
            PopulateModelsForCurrentProvider();
        }

        private void SaveModelSelection()
        {
            if (string.IsNullOrWhiteSpace(_modelBox.Text)) return;
            _settings.Model = _modelBox.Text.Trim();
            AiSettingsStore.Save(_settings);
        }

        private async Task ValidateSelectedModelAsync()
        {
            _statusLabel.Text = "Validating model...";
            _btnValidateModel.Enabled = false;
            try
            {
                string apiKey = AiSettingsStore.GetApiKey(_settings);
                var result = await _activeProvider.ValidateModelAsync(_settings, apiKey, CancellationToken.None);
                _statusLabel.Text = result.Message;
                MessageBox.Show(this, result.Message, "Model Check",
                    MessageBoxButtons.OK, result.IsValid ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                _statusLabel.Text = "Validation error.";
                MessageBox.Show(this, StructuredLogger.RedactSecrets(ex.Message), "Model Check", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnValidateModel.Enabled = true;
            }
        }

        private void PromptForApiKey()
        {
            var info = ProviderRegistry.Get(_settings.Provider);
            using (var dlg = new Form())
            {
                dlg.Text = $"{info.Name} API Key";
                dlg.Size = new Size(460, 180);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;

                var lbl = new Label
                {
                    Text = $"Enter your {info.Name} API Key (protected via Windows DPAPI):",
                    Location = new Point(14, 14),
                    AutoSize = true
                };
                var txt = new TextBox
                {
                    Location = new Point(14, 42),
                    Width = 416,
                    UseSystemPasswordChar = true,
                    Text = AiSettingsStore.GetApiKey(_settings, info.Name)
                };
                var link = new LinkLabel
                {
                    Text = "Get API Key: " + info.KeyUrl,
                    Location = new Point(14, 74),
                    AutoSize = true
                };
                link.Click += (s, e) =>
                {
                    try { Process.Start(new ProcessStartInfo(info.KeyUrl) { UseShellExecute = true }); } catch { }
                };

                var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Location = new Point(268, 104), Width = 78 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(352, 104), Width = 78 };

                dlg.Controls.AddRange(new Control[] { lbl, txt, link, ok, cancel });
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;

                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    AiSettingsStore.SetApiKey(_settings, info.Name, txt.Text);
                    AiSettingsStore.Save(_settings);
                    _statusLabel.Text = $"{info.Name} API Key saved securely (DPAPI).";
                }
            }
        }

        private void LoadPersistedHistory()
        {
            if (!_settings.PersistConversationHistory) return;
            var entries = AiSettingsStore.LoadHistory();
            foreach (var entry in entries.Skip(Math.Max(0, entries.Count - 20)))
            {
                _persistedHistory.Add(entry);
                AppendChat(entry.Role, entry.Text, entry.Role == "You" ? Color.FromArgb(20, 92, 175) : Color.FromArgb(28, 38, 52), persist: false);
            }
        }

        private void AppendWelcomeMessage()
        {
            if (_chatBox.TextLength == 0)
            {
                AppendChat("System",
                    "Welcome to ITQAN Revit AI & MCP! Select a provider/model, configure your API Key, and ask about or modify your active Revit model.\n" +
                    "مرحباً بك في مساعد إتقان للذكاء الاصطناعي في ريفيت! يمكنك الاستعلام عن المشروع أو تنفيذ أوامر النمذجة بأمان.",
                    Color.FromArgb(70, 95, 130), persist: false);
            }
        }

        private void ClearConversation()
        {
            _activeProvider.ClearHistory();
            _persistedHistory.Clear();
            AiSettingsStore.SaveHistory(_persistedHistory);
            _chatBox.Clear();
            AppendWelcomeMessage();
            _statusLabel.Text = "Conversation cleared.";
        }

        private async Task SendCurrentMessageAsync()
        {
            if (TrialGuard.IsExpired(out _))
            {
                TrialGuard.ShowExpiredDialog();
                return;
            }

            string userText = _inputBox.Text.Trim();
            if (string.IsNullOrEmpty(userText)) return;

            _inputBox.Clear();
            AppendChat("You", userText, Color.FromArgb(20, 92, 175));

            _btnSend.Enabled = false;
            _btnCancel.Enabled = true;
            _providerBox.Enabled = false;
            _modelBox.Enabled = false;
            _statusLabel.Text = $"Thinking via {_settings.Provider} ({_settings.Model})...";

            _activeCts?.Dispose();
            _activeCts = new CancellationTokenSource();
            var ct = _activeCts.Token;

            string expectedDocKey = RevitApiDispatcher.Instance.CaptureActiveDocumentKey();
            string apiKey = AiSettingsStore.GetApiKey(_settings);

            try
            {
                string reply = await _activeProvider.SendMessageAsync(
                    userText,
                    _settings,
                    apiKey,
                    (req, token) => ExecuteToolSafelyAsync(req, expectedDocKey, token),
                    logMsg => SafeUiInvoke(() => AppendChat("Tool", logMsg, Color.FromArgb(100, 110, 125), persist: false)),
                    ct);

                AppendChat(_settings.Provider, reply, Color.FromArgb(25, 35, 50));
                _statusLabel.Text = "Ready";
            }
            catch (OperationCanceledException)
            {
                AppendChat("System", "Request cancelled by user.", Color.FromArgb(165, 100, 20), persist: false);
                _statusLabel.Text = "Cancelled";
            }
            catch (Exception ex)
            {
                string safeMsg = StructuredLogger.RedactSecrets(ex.Message);
                StructuredLogger.Error("AIChat", "AI request failed", ex);
                AppendChat("Error", safeMsg, Color.FromArgb(180, 40, 40), persist: false);
                _statusLabel.Text = "Error";
            }
            finally
            {
                _btnSend.Enabled = true;
                _btnCancel.Enabled = false;
                _providerBox.Enabled = true;
                _modelBox.Enabled = true;
            }
        }

        private async Task<object> ExecuteToolSafelyAsync(AiToolCallRequest req, string expectedDocKey, CancellationToken ct)
        {
            if (_safetyGuard.TryGetRecordedResult(req.CallId, out object cachedResult))
            {
                return cachedResult;
            }

            var decision = await _safetyGuard.AuthorizeAsync(
                req.ToolName,
                req.CallId,
                req.Arguments,
                _settings.ConfirmModifyingTools,
                ConfirmToolOnUiThreadAsync,
                ct).ConfigureAwait(false);

            if (!decision.Allowed)
            {
                return new { executed = false, error = decision.DenialReason };
            }

            object result = await RevitApiDispatcher.Instance.ExecuteCommandAsync(
                decision.ToolDefinition.Name,
                req.CallId,
                decision.NormalizedArguments,
                expectedDocKey,
                ct).ConfigureAwait(false);

            _safetyGuard.RecordExecution(req.CallId, result);
            return result;
        }

        private Task<bool> ConfirmToolOnUiThreadAsync(RevitToolDefinition tool, JObject args, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            SafeUiInvoke(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    tcs.TrySetResult(false);
                    return;
                }

                string summary = ToolSafetyGuard.FormatSummary(tool, args);
                var dr = MessageBox.Show(
                    this,
                    $"The AI assistant requests to execute a Revit operation:\n\n{summary}\n\nAllow execution?",
                    $"Confirm Revit Operation (Safety Level {(int)tool.SafetyLevel})",
                    MessageBoxButtons.YesNo,
                    tool.SafetyLevel == ToolSafetyLevel.Level4DeleteOrDynamic ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2);

                tcs.TrySetResult(dr == DialogResult.Yes);
            });
            return tcs.Task;
        }

        private void SafeUiInvoke(Action action)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
                BeginInvoke(action);
            else
                action();
        }

        private void AppendChat(string sender, string text, Color color, bool persist = true)
        {
            if (IsDisposed) return;

            bool isArabic = ContainsArabic(text);
            _chatBox.SelectionStart = _chatBox.TextLength;
            _chatBox.SelectionLength = 0;
            _chatBox.SelectionAlignment = isArabic ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _chatBox.SelectionColor = color;
            _chatBox.SelectionFont = new Font(_chatBox.Font, FontStyle.Bold);
            _chatBox.AppendText($"[{sender}] ");

            _chatBox.SelectionColor = Color.FromArgb(30, 35, 45);
            _chatBox.SelectionFont = new Font(_chatBox.Font, FontStyle.Regular);
            _chatBox.AppendText((text ?? string.Empty) + Environment.NewLine + Environment.NewLine);
            _chatBox.ScrollToCaret();

            if (persist && _settings.PersistConversationHistory)
            {
                _persistedHistory.Add(new AiConversationEntry
                {
                    TimestampUtc = DateTime.UtcNow,
                    Role = sender,
                    Text = text
                });
                AiSettingsStore.SaveHistory(_persistedHistory);
            }
        }

        private static bool ContainsArabic(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char c in text)
            {
                if (c >= '\u0600' && c <= '\u06FF') return true;
            }
            return false;
        }
    }
}

