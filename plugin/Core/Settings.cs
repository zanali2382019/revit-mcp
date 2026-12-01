using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
#if !NO_XAML
using revit_mcp_plugin.UI;
#endif

namespace revit_mcp_plugin.Core
{
    [Transaction(TransactionMode.Manual)]
    public class Settings : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
#if !NO_XAML
            SettingsWindow window = new SettingsWindow();
            _ = new System.Windows.Interop.WindowInteropHelper(window)
            {
                Owner = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle
            };
            window.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen;

            window.Show();
#else
            RevitApiDispatcher.Instance.Initialize(commandData.Application);
            using (var status = new revit_mcp_plugin.UI.StatusForm())
            {
                status.ShowDialog();
            }
#endif
            return Result.Succeeded;
        }
    }
}
