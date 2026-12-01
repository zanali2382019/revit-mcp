using System;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Core
{
    public class Application : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                StructuredLogger.Info("Startup", $"ITQAN Revit MCP starting on Revit {application.ControlledApplication.VersionNumber}.");
                TrialGuard.Instance.StartBackgroundVerification();

                RibbonPanel mcpPanel = application.CreateRibbonPanel("ITQAN / Revit MCP");
                string assemblyPath = Assembly.GetExecutingAssembly().Location;

                var aiChatBtn = new PushButtonData(
                    "ID_EXCMD_ITQAN_AI_CHAT",
                    "Revit MCP:\r\nAI Chat",
                    assemblyPath,
                    "revit_mcp_plugin.Core.AIChatCommand")
                {
                    ToolTip = "Open ITQAN Multi-Provider AI Chat for Revit",
                    Image = LoadIcon("icon-16.png"),
                    LargeImage = LoadIcon("icon-32.png")
                };
                mcpPanel.AddItem(aiChatBtn);

                var statusBtn = new PushButtonData(
                    "ID_EXCMD_ITQAN_STATUS",
                    "Revit MCP:\r\nStatus",
                    assemblyPath,
                    "revit_mcp_plugin.Core.StatusCommand")
                {
                    ToolTip = "View Revit MCP diagnostics, license, AI provider, and server status",
                    Image = LoadIcon("settings-16.png"),
                    LargeImage = LoadIcon("settings-32.png")
                };
                mcpPanel.AddItem(statusBtn);

                var serverBtn = new PushButtonData(
                    "ID_EXCMD_TOGGLE_REVIT_MCP",
                    "MCP Server\r\nSwitch",
                    assemblyPath,
                    "revit_mcp_plugin.Core.MCPServiceConnection")
                {
                    ToolTip = "Start / Stop optional local MCP server (127.0.0.1:8080)",
                    Image = LoadIcon("icon-16.png"),
                    LargeImage = LoadIcon("icon-32.png")
                };
                mcpPanel.AddItem(serverBtn);

                var settingsBtn = new PushButtonData(
                    "ID_EXCMD_MCP_SETTINGS",
                    "CommandSet\r\nSettings",
                    assemblyPath,
                    "revit_mcp_plugin.Core.Settings")
                {
                    ToolTip = "Configure RevitMCPCommandSet commands",
                    Image = LoadIcon("settings-16.png"),
                    LargeImage = LoadIcon("settings-32.png")
                };
                mcpPanel.AddItem(settingsBtn);

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StructuredLogger.Error("Startup", "OnStartup failed", ex);
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                if (SocketService.Instance.IsRunning)
                {
                    SocketService.Instance.Stop();
                }
                RevitApiDispatcher.Instance.Shutdown();
            }
            catch (Exception ex)
            {
                StructuredLogger.Error("Shutdown", "OnShutdown error", ex);
            }

            return Result.Succeeded;
        }

        private static BitmapImage LoadIcon(string fileName)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream(fileName))
                {
                    if (stream != null)
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.StreamSource = stream;
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        bmp.Freeze();
                        return bmp;
                    }
                }
                return new BitmapImage(new Uri($"/RevitMCPPlugin;component/Core/Ressources/{fileName}", UriKind.RelativeOrAbsolute));
            }
            catch
            {
                return null;
            }
        }
    }
}
