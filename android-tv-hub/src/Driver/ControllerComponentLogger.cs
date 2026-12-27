using System;
using Crestron.DeviceDrivers.EntityModel.Logging;
using Crestron.DeviceDrivers.SDK;

namespace AndroidTvHubDriver
{
    public sealed class ControllerComponentLogger : IComponentLogger
    {
        private readonly DriverControllerLogger _log;
        private readonly string _id;

        public ControllerComponentLogger(DriverControllerLogger log, string controllerId)
        {
            _log = log;
            _id = controllerId;
        }

        public bool TraceEnabled => IsEnabled(LogEntryLevel.Trace);
        public bool DebugEnabled => IsEnabled(LogEntryLevel.Debug);
        public bool InfoEnabled => IsEnabled(LogEntryLevel.Info);
        public bool WarningEnabled => IsEnabled(LogEntryLevel.Warning);
        public bool ErrorEnabled => IsEnabled(LogEntryLevel.Error);
        public bool RxDebugEnabled => false;
        public bool TxDebugEnabled => false;

        public LogEntryLevel GetLoggingLevel() => _log == null ? LogEntryLevel.Off : _log.GetCurrentLevel(_id);
        public void SetLoggingLevel(LogEntryLevel level) { }
        public bool IsEnabled(LogEntryLevel level) => _log != null && _log.IsEnabled(_id, level);
        public void LogMessage(LogEntryLevel level, string message, params object[] args) => _log?.Log(_id, level, message, args);
        public void Trace(string message, params object[] args) => LogMessage(LogEntryLevel.Trace, message, args);
        public void Debug(string message, params object[] args) => LogMessage(LogEntryLevel.Debug, message, args);
        public void Info(string message, params object[] args) => LogMessage(LogEntryLevel.Info, message, args);
        public void Warning(string message, params object[] args) => LogMessage(LogEntryLevel.Warning, message, args);
        public void Error(string message, params object[] args) => LogMessage(LogEntryLevel.Error, message, args);
        public void InternalError(string message, params object[] args) => LogMessage(LogEntryLevel.Error, "Internal Error: " + message, args);
        public void Exception(Exception exception, string message, params object[] args) => _log?.Exception(_id, exception, message, args);
    }
}
