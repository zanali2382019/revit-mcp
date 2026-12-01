using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RevitMCPInstaller
{
    internal static class Program
    {
        public const string InstallRoot = @"C:\Program Files\ITQAN\RevitMCP";
        public const string LogsRoot = @"ITQAN\RevitMCP\Logs";
        public const string AddinClientId = "090A4C8C-61DC-426D-87DF-E4BAE0F80EC1";

        [STAThread]
        private static int Main(string[] args)
        {
            bool silent = false;
            bool uninstall = false;
            string targetVersion = null;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "/silent", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(arg, "--silent", StringComparison.OrdinalIgnoreCase))
                {
                    silent = true;
                }
                else if (string.Equals(arg, "/uninstall", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(arg, "--uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    uninstall = true;
                }
                else if ((string.Equals(arg, "/version", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(arg, "--version", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length)
                {
                    targetVersion = args[++i];
                }
            }

            if (silent)
            {
                return RunSilent(uninstall, targetVersion);
            }

            if (uninstall && !string.IsNullOrEmpty(targetVersion))
            {
                return RunSilent(true, targetVersion);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallerForm());
            return 0;
        }

        private static int RunSilent(bool uninstall, string targetVersion)
        {
            try
            {
                var detected = InstallerCore.DetectRevitInstallations();
                var targets = new List<RevitInstallInfo>();

                foreach (var item in detected)
                {
                    if (!string.IsNullOrEmpty(targetVersion) &&
                        !string.Equals(item.Version, targetVersion, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (uninstall || item.HasPayload)
                        targets.Add(item);
                }

                if (targets.Count == 0 && !string.IsNullOrEmpty(targetVersion) && uninstall)
                {
                    targets.Add(new RevitInstallInfo { Version = targetVersion, ExePath = "" });
                }

                if (targets.Count == 0)
                {
                    InstallerCore.WriteLog("Silent mode: No matching supported Revit installations found.");
                    return 1;
                }

                foreach (var t in targets)
                {
                    if (InstallerCore.IsRevitVersionRunning(t.Version))
                    {
                        InstallerCore.WriteLog("Silent mode aborted: Revit " + t.Version + " is currently running.");
                        return 2;
                    }

                    if (uninstall)
                        InstallerCore.Uninstall(t.Version, InstallerCore.WriteLog);
                    else
                        InstallerCore.Install(t.Version, InstallerCore.WriteLog);
                }

                return 0;
            }
            catch (Exception ex)
            {
                InstallerCore.WriteLog("Silent mode error: " + ex.ToString());
                return 1;
            }
        }
    }

    internal sealed class RevitInstallInfo
    {
        public string Version { get; set; }
        public string ExePath { get; set; }
        public bool IsDetected { get { return !string.IsNullOrEmpty(ExePath) && File.Exists(ExePath); } }
        public bool HasPayload { get; set; }
        public bool IsInstalled { get; set; }
    }

    internal sealed class PayloadEntry
    {
        public string Version { get; set; }
        public string ResourceName { get; set; }
        public string RelativePath { get; set; }
        public string Sha256 { get; set; }
    }

    internal static class InstallerCore
    {
        private static readonly string[] SupportedVersions = new[] { "2024", "2025", "2026" };

        public static string GetLogDirectory()
        {
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string dir = Path.Combine(progData, Program.LogsRoot);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void WriteLog(string message)
        {
            try
            {
                string logFile = Path.Combine(GetLogDirectory(), "install-" + DateTime.UtcNow.ToString("yyyyMMdd") + ".log");
                File.AppendAllText(logFile, DateTime.UtcNow.ToString("O") + " " + message + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        public static List<PayloadEntry> LoadManifest()
        {
            var list = new List<PayloadEntry>();
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("payload_manifest.txt"))
            {
                if (s == null) return list;
                using (var reader = new StreamReader(s, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        string[] parts = line.Split('|');
                        if (parts.Length != 4) continue;
                        list.Add(new PayloadEntry
                        {
                            Version = parts[0].Trim(),
                            ResourceName = parts[1].Trim(),
                            RelativePath = parts[2].Trim(),
                            Sha256 = parts[3].Trim()
                        });
                    }
                }
            }
            return list;
        }

        public static HashSet<string> GetPayloadVersions()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in LoadManifest())
            {
                set.Add(entry.Version);
            }
            return set;
        }

        public static List<RevitInstallInfo> DetectRevitInstallations()
        {
            var payloadVersions = GetPayloadVersions();
            var results = new List<RevitInstallInfo>();

            foreach (string ver in SupportedVersions)
            {
                string exe = FindRevitExe(ver);
                results.Add(new RevitInstallInfo
                {
                    Version = ver,
                    ExePath = exe,
                    HasPayload = payloadVersions.Contains(ver),
                    IsInstalled = IsAddinInstalled(ver)
                });
            }

            return results;
        }

        public static string FindRevitExe(string version)
        {
            // 1. Check standard Autodesk Uninstall registry entries (handles custom drives like D:\)
            string[] regRoots = new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\Autodesk\Revit\" + version
            };

            foreach (string rootPath in regRoots)
            {
                try
                {
                    using (RegistryKey root = Registry.LocalMachine.OpenSubKey(rootPath))
                    {
                        if (root == null) continue;

                        string directLoc = root.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(directLoc))
                        {
                            string candidate = Path.Combine(directLoc.Trim('"'), "Revit.exe");
                            if (File.Exists(candidate)) return candidate;
                        }

                        foreach (string subName in root.GetSubKeyNames())
                        {
                            using (RegistryKey sub = root.OpenSubKey(subName))
                            {
                                if (sub == null) continue;
                                string disp = sub.GetValue("DisplayName") as string ?? "";
                                string loc = sub.GetValue("InstallLocation") as string ?? "";
                                if (string.IsNullOrEmpty(loc)) continue;

                                if (disp.IndexOf("Revit " + version, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    loc.IndexOf("Revit " + version, StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    string c1 = Path.Combine(loc.Trim('"'), "Revit.exe");
                                    if (File.Exists(c1)) return c1;
                                    string c2 = Path.Combine(loc.Trim('"'), "Revit " + version, "Revit.exe");
                                    if (File.Exists(c2)) return c2;
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            // 2. Check standard drives
            foreach (string drive in new[] { "C:", "D:", "E:" })
            {
                string[] candidates = new[]
                {
                    drive + @"\Program Files\Autodesk\Revit " + version + @"\Revit.exe",
                    drive + @"\Program Files\Autodesk\Autodesk Revit " + version + @"\Revit.exe"
                };
                foreach (string c in candidates)
                {
                    if (File.Exists(c)) return c;
                }
            }

            return null;
        }

        public static bool IsRevitVersionRunning(string version)
        {
            Process[] procs = Process.GetProcessesByName("Revit");
            foreach (Process p in procs)
            {
                try
                {
                    string path = p.MainModule != null ? p.MainModule.FileName : "";
                    if (string.IsNullOrEmpty(path) ||
                        path.IndexOf("Revit " + version, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf(version, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
                catch
                {
                    // If MainModule is inaccessible due to privilege, conservatively assume running
                    return true;
                }
            }
            return false;
        }

        public static string GetInstallDir(string version)
        {
            return Path.Combine(Program.InstallRoot, version);
        }

        public static string GetAddinFilePath(string version)
        {
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            return Path.Combine(progData, @"Autodesk\Revit\Addins\" + version + @"\RevitMCP.addin");
        }

        public static bool IsAddinInstalled(string version)
        {
            string dll = Path.Combine(GetInstallDir(version), "RevitMCPPlugin.dll");
            string addin = GetAddinFilePath(version);
            return File.Exists(dll) && File.Exists(addin);
        }

        public static void Install(string version, Action<string> log)
        {
            if (IsRevitVersionRunning(version))
            {
                throw new InvalidOperationException("Autodesk Revit " + version + " is currently running. Please close it before installing or updating.");
            }

            var allEntries = LoadManifest();
            var entries = new List<PayloadEntry>();
            foreach (var e in allEntries)
            {
                if (string.Equals(e.Version, version, StringComparison.OrdinalIgnoreCase))
                    entries.Add(e);
            }

            if (entries.Count == 0)
            {
                throw new InvalidOperationException("No compatible payload is embedded for Revit " + version + ".");
            }

            string installDir = GetInstallDir(version);
            string addinPath = GetAddinFilePath(version);
            string stagingDir = Path.Combine(Path.GetTempPath(), "RevitMCP_Stage_" + Guid.NewGuid().ToString("N"));
            string backupDir = Path.Combine(Path.GetTempPath(), "RevitMCP_Backup_" + Guid.NewGuid().ToString("N"));
            string backupAddin = backupDir + "_addin.bak";
            bool hadExistingDir = Directory.Exists(installDir);
            bool hadExistingAddin = File.Exists(addinPath);

            try
            {
                log("Extracting and verifying payload for Revit " + version + " (" + entries.Count + " files)...");
                Directory.CreateDirectory(stagingDir);

                Assembly asm = Assembly.GetExecutingAssembly();
                foreach (var entry in entries)
                {
                    string targetFile = Path.Combine(stagingDir, entry.RelativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetFile));

                    using (Stream resStream = asm.GetManifestResourceStream(entry.ResourceName))
                    {
                        if (resStream == null)
                            throw new InvalidOperationException("Missing embedded resource: " + entry.ResourceName);

                        using (FileStream fs = File.Create(targetFile))
                        {
                            resStream.CopyTo(fs);
                        }
                    }

                    string actualHash = ComputeSha256(targetFile);
                    if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("SHA-256 verification failed for " + entry.RelativePath);
                    }
                }

                log("SHA-256 verification passed for all files.");

                // Backup existing installation for transactional rollback
                if (hadExistingDir)
                {
                    log("Backing up existing installation...");
                    CopyDirectory(installDir, backupDir);
                }
                if (hadExistingAddin)
                {
                    File.Copy(addinPath, backupAddin, true);
                }

                // Replace installation directory
                if (Directory.Exists(installDir))
                {
                    Directory.Delete(installDir, true);
                }
                CopyDirectory(stagingDir, installDir);

                // Write .addin manifest pointing to version-specific plugin DLL
                string pluginDll = Path.Combine(installDir, "RevitMCPPlugin.dll");
                if (!File.Exists(pluginDll))
                    throw new InvalidOperationException("Installed RevitMCPPlugin.dll not found after extraction.");

                Directory.CreateDirectory(Path.GetDirectoryName(addinPath));
                string addinXml =
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
                    "<RevitAddIns>\r\n" +
                    "  <AddIn Type=\"Application\">\r\n" +
                    "    <Name>ITQAN Revit AI &amp; MCP</Name>\r\n" +
                    "    <Assembly>" + System.Security.SecurityElement.Escape(pluginDll) + "</Assembly>\r\n" +
                    "    <FullClassName>revit_mcp_plugin.Core.Application</FullClassName>\r\n" +
                    "    <ClientId>" + Program.AddinClientId + "</ClientId>\r\n" +
                    "    <VendorId>ITQAN</VendorId>\r\n" +
                    "    <VendorDescription>ITQAN Engineering Services &amp; Consulting</VendorDescription>\r\n" +
                    "  </AddIn>\r\n" +
                    "</RevitAddIns>\r\n";
                File.WriteAllText(addinPath, addinXml, Encoding.UTF8);

                log("Installed Revit " + version + " add-in to: " + installDir);
                log("Manifest written to: " + addinPath);
            }
            catch (Exception ex)
            {
                log("Installation failed, rolling back: " + ex.Message);
                try
                {
                    if (hadExistingDir && Directory.Exists(backupDir))
                    {
                        if (Directory.Exists(installDir)) Directory.Delete(installDir, true);
                        CopyDirectory(backupDir, installDir);
                    }
                    if (hadExistingAddin && File.Exists(backupAddin))
                    {
                        File.Copy(backupAddin, addinPath, true);
                    }
                }
                catch { }
                throw;
            }
            finally
            {
                try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
                try { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true); } catch { }
                try { if (File.Exists(backupAddin)) File.Delete(backupAddin); } catch { }
            }
        }

        public static void Uninstall(string version, Action<string> log)
        {
            if (IsRevitVersionRunning(version))
            {
                throw new InvalidOperationException("Autodesk Revit " + version + " is currently running. Please close it before uninstalling.");
            }

            string addinPath = GetAddinFilePath(version);
            if (File.Exists(addinPath))
            {
                File.Delete(addinPath);
                log("Removed manifest: " + addinPath);
            }

            string installDir = GetInstallDir(version);
            if (Directory.Exists(installDir))
            {
                Directory.Delete(installDir, true);
                log("Removed installation folder: " + installDir);
            }

            log("Preserved user configuration and API keys in %LocalAppData%\\RevitMCP.");
        }

        private static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                    sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
            }
            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
            }
        }
    }

    internal sealed class InstallerForm : Form
    {
        private readonly ComboBox _versionBox;
        private readonly ListView _statusList;
        private readonly Button _btnInstall;
        private readonly Button _btnUninstall;
        private readonly Button _btnOpenRevit;
        private readonly ProgressBar _progressBar;
        private readonly TextBox _logBox;
        private List<RevitInstallInfo> _installations;

        public InstallerForm()
        {
            Text = "ITQAN Revit AI & MCP — Setup";
            Size = new Size(680, 520);
            MinimumSize = new Size(620, 460);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            BackColor = Color.FromArgb(245, 247, 250);
            Font = new Font("Segoe UI", 9.5f);

            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 70,
                BackColor = Color.FromArgb(20, 42, 76),
                Padding = new Padding(16, 12, 16, 10)
            };
            header.Controls.Add(new Label
            {
                Text = "ITQAN Revit AI & MCP Platform Installer",
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 13f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(16, 12)
            });
            header.Controls.Add(new Label
            {
                Text = "مثبت إضافة إتقان للذكاء الاصطناعي و MCP في ريفيت",
                ForeColor = Color.FromArgb(190, 210, 235),
                Font = new Font("Segoe UI", 9.5f),
                AutoSize = true,
                Location = new Point(18, 40)
            });

            _statusList = new ListView
            {
                Location = new Point(16, 84),
                Size = new Size(632, 110),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true
            };
            _statusList.Columns.Add("Revit Version", 100);
            _statusList.Columns.Add("Detected", 80);
            _statusList.Columns.Add("Payload", 100);
            _statusList.Columns.Add("Add-In Status", 110);
            _statusList.Columns.Add("Revit.exe Path", 230);

            var lblTarget = new Label
            {
                Text = "Target Version:",
                Location = new Point(16, 206),
                AutoSize = true
            };
            _versionBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(116, 202),
                Width = 110
            };

            _btnInstall = new Button
            {
                Text = "Install / Update Add-in",
                Location = new Point(238, 200),
                Size = new Size(165, 30),
                BackColor = Color.FromArgb(20, 92, 175),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            _btnInstall.FlatAppearance.BorderSize = 0;

            _btnUninstall = new Button
            {
                Text = "Uninstall",
                Location = new Point(410, 200),
                Size = new Size(100, 30),
                BackColor = Color.FromArgb(170, 55, 55),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            _btnUninstall.FlatAppearance.BorderSize = 0;

            _btnOpenRevit = new Button
            {
                Text = "Open Revit 2025",
                Location = new Point(518, 200),
                Size = new Size(130, 30),
                BackColor = Color.FromArgb(46, 125, 91),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            _btnOpenRevit.FlatAppearance.BorderSize = 0;

            _progressBar = new ProgressBar
            {
                Location = new Point(16, 240),
                Size = new Size(632, 18),
                Minimum = 0,
                Maximum = 100
            };

            _logBox = new TextBox
            {
                Location = new Point(16, 268),
                Size = new Size(632, 200),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White,
                Font = new Font("Consolas", 9f)
            };

            Controls.AddRange(new Control[]
            {
                header, _statusList, lblTarget, _versionBox,
                _btnInstall, _btnUninstall, _btnOpenRevit, _progressBar, _logBox
            });

            _versionBox.SelectedIndexChanged += (s, e) => UpdateActionButtons();
            _btnInstall.Click += (s, e) => OnInstallClicked();
            _btnUninstall.Click += (s, e) => OnUninstallClicked();
            _btnOpenRevit.Click += (s, e) => OnOpenRevitClicked();

            RefreshStatus();
        }

        private void RefreshStatus()
        {
            _installations = InstallerCore.DetectRevitInstallations();
            _statusList.Items.Clear();
            string prevSelected = _versionBox.SelectedItem as string;
            _versionBox.Items.Clear();

            string defaultSel = null;
            foreach (var info in _installations)
            {
                var item = new ListViewItem("Revit " + info.Version);
                item.SubItems.Add(info.IsDetected ? "Yes" : "No");
                item.SubItems.Add(info.HasPayload ? "Supported" : "Unavailable");
                item.SubItems.Add(info.IsInstalled ? "Installed" : "Not Installed");
                item.SubItems.Add(info.IsDetected ? info.ExePath : "-");
                _statusList.Items.Add(item);

                _versionBox.Items.Add(info.Version);
                if (defaultSel == null && info.IsDetected && info.HasPayload)
                    defaultSel = info.Version;
            }

            if (!string.IsNullOrEmpty(prevSelected) && _versionBox.Items.Contains(prevSelected))
                _versionBox.SelectedItem = prevSelected;
            else if (defaultSel != null)
                _versionBox.SelectedItem = defaultSel;
            else if (_versionBox.Items.Count > 0)
                _versionBox.SelectedIndex = 0;

            UpdateActionButtons();
        }

        private RevitInstallInfo GetSelectedInfo()
        {
            string ver = _versionBox.SelectedItem as string;
            foreach (var info in _installations)
            {
                if (info.Version == ver) return info;
            }
            return null;
        }

        private void UpdateActionButtons()
        {
            var info = GetSelectedInfo();
            if (info == null) return;
            _btnOpenRevit.Text = "Open Revit " + info.Version;
            _btnOpenRevit.Enabled = info.IsDetected;
            _btnInstall.Enabled = info.HasPayload;
            _btnUninstall.Enabled = info.IsInstalled;
        }

        private void AppendLog(string msg)
        {
            InstallerCore.WriteLog(msg);
            _logBox.AppendText(msg + Environment.NewLine);
        }

        private void OnInstallClicked()
        {
            var info = GetSelectedInfo();
            if (info == null) return;

            try
            {
                _progressBar.Value = 20;
                InstallerCore.Install(info.Version, AppendLog);
                _progressBar.Value = 100;
                RefreshStatus();
                MessageBox.Show(this,
                    "ITQAN Revit AI & MCP for Revit " + info.Version + " installed successfully!\nتم تثبيت الإضافة بنجاح.",
                    "Setup Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                _progressBar.Value = 0;
                AppendLog("ERROR: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Installation Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnUninstallClicked()
        {
            var info = GetSelectedInfo();
            if (info == null) return;

            try
            {
                _progressBar.Value = 30;
                InstallerCore.Uninstall(info.Version, AppendLog);
                _progressBar.Value = 100;
                RefreshStatus();
                MessageBox.Show(this,
                    "ITQAN Revit AI & MCP for Revit " + info.Version + " uninstalled.\nتمت إزالة الإضافة بنجاح.",
                    "Uninstall Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                _progressBar.Value = 0;
                AppendLog("ERROR: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Uninstall Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnOpenRevitClicked()
        {
            var info = GetSelectedInfo();
            if (info == null || !info.IsDetected) return;

            try
            {
                Process.Start(new ProcessStartInfo(info.ExePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Launch Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

