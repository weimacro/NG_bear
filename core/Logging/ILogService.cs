using System;
using System.Collections.ObjectModel;

namespace NG_bear.core.Logging
{
    public interface ILogService
    {
        // 界面绑定的集合（只包含要显示的日志，Detail 级别不会进来）
        ObservableCollection<LogEntry> Logs { get; }

        // 有新日志时触发（界面用它自动滚到底部）
        event Action? LogAdded;

        void Log(LogLevel level, string module, string message);

        void Info(string module, string message);
        void Action(string module, string message);
        void Warning(string module, string message);
        void Error(string module, string message);

        // 细节日志：只写本地文件，不在日志 HUD / 日志页显示
        void Detail(string module, string message);
    }
}
