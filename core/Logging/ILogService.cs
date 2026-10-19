using System;
using System.Collections.ObjectModel;

namespace NG_bear.core.Logging
{
    public interface ILogService
    {
        // 界面绑定的集合
        ObservableCollection<LogEntry> Logs { get; }

        // 有新日志时触发（界面用它自动滚到底部）
        event Action? LogAdded;

        void Log(LogLevel level, string module, string message);

        void Info(string module, string message);
        void Action(string module, string message);
        void Warning(string module, string message);
        void Error(string module, string message);
    }
}
