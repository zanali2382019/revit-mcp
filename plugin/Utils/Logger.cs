using RevitMCPSDK.API.Interfaces;
using System;

namespace revit_mcp_plugin.Utils
{
    public class Logger : ILogger
    {
        private LogLevel _currentLogLevel = LogLevel.Info;

        public void Log(LogLevel level, string message, params object[] args)
        {
            if (level < _currentLogLevel)
                return;

            string formattedMessage = args != null && args.Length > 0 ? string.Format(message, args) : message;
            StructuredLogger.Write(level.ToString().ToUpperInvariant(), "MCP", formattedMessage);
        }

        public void Debug(string message, params object[] args) => Log(LogLevel.Debug, message, args);
        public void Info(string message, params object[] args) => Log(LogLevel.Info, message, args);
        public void Warning(string message, params object[] args) => Log(LogLevel.Warning, message, args);
        public void Error(string message, params object[] args) => Log(LogLevel.Error, message, args);
    }
}
