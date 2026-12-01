using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using revit_mcp_plugin.Licensing;

namespace revit_mcp_plugin.Core
{
    [Transaction(TransactionMode.Manual)]
    public class MCPServiceConnection : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (TrialGuard.IsExpired(out _))
                {
                    TrialGuard.ShowExpiredDialog();
                    return Result.Cancelled;
                }

                SocketService service = SocketService.Instance;

                if (service.IsRunning)
                {
                    service.Stop();
                    TaskDialog.Show("Revit MCP", "Local MCP Server stopped (127.0.0.1:" + service.Port + ").");
                }
                else
                {
                    service.Initialize(commandData.Application);
                    service.Start();
                    if (service.IsRunning)
                    {
                        TaskDialog.Show("Revit MCP", "Local MCP Server started on 127.0.0.1:" + service.Port + ".");
                    }
                    else
                    {
                        TaskDialog.Show("Revit MCP", "Failed to start Local MCP Server:\n" + service.LastError);
                    }
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
