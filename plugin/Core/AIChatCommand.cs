using System;
using System.Diagnostics;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.UI;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Core
{
    internal sealed class Win32WindowOwner : IWin32Window
    {
        public IntPtr Handle { get; }
        public Win32WindowOwner(IntPtr handle) => Handle = handle;
    }

    [Transaction(TransactionMode.Manual)]
    public class AIChatCommand : IExternalCommand
    {
        private static ChatForm _chatForm;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitApiDispatcher.Instance.Initialize(commandData.Application);

                if (TrialGuard.IsExpired(out _))
                {
                    TrialGuard.ShowExpiredDialog();
                    return Result.Cancelled;
                }

                if (_chatForm == null || _chatForm.IsDisposed)
                {
                    _chatForm = new ChatForm();
                }

                if (!_chatForm.Visible)
                {
                    IntPtr revitHwnd = Process.GetCurrentProcess().MainWindowHandle;
                    if (revitHwnd != IntPtr.Zero)
                        _chatForm.Show(new Win32WindowOwner(revitHwnd));
                    else
                        _chatForm.Show();
                }
                else
                {
                    if (_chatForm.WindowState == FormWindowState.Minimized)
                        _chatForm.WindowState = FormWindowState.Normal;
                    _chatForm.Activate();
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StructuredLogger.Error("AIChatCommand", "Failed to open AI Chat", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class StatusCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitApiDispatcher.Instance.Initialize(commandData.Application);
                using (var dlg = new StatusForm())
                {
                    IntPtr revitHwnd = Process.GetCurrentProcess().MainWindowHandle;
                    if (revitHwnd != IntPtr.Zero)
                        dlg.ShowDialog(new Win32WindowOwner(revitHwnd));
                    else
                        dlg.ShowDialog();
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StructuredLogger.Error("StatusCommand", "Failed to open Status dialog", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}

