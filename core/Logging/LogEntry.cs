using System;
using System.Windows.Media;

namespace NG_bear.core.Logging
{
    // 日志级别：决定这一行在日志 HUD 里显示成什么颜色
    // Detail：只写本地文件、不在界面显示（排查用的细节）
    public enum LogLevel
    {
        Info,
        Warning,
        Error,
        Action,
        Detail
    }

    public class LogEntry
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public LogLevel Level { get; set; }
        public string Module { get; set; } = "";   // 执行动作/功能，如 [状态机]、[账号切换]
        public string Message { get; set; } = "";  // 输出内容

        // 界面直接绑定这一行，格式：[14:30:15.123] [状态机] 切换状态: 登录界面
        public string FormattedText =>
            $"[{Timestamp:HH:mm:ss.fff}] [{Module}] {Message}";

        // 用系统自带的画刷（已 Freeze，可以跨线程安全共享）
        public Brush Color => Level switch
        {
            LogLevel.Info => Brushes.LightGray,
            LogLevel.Warning => Brushes.Orange,
            LogLevel.Error => Brushes.IndianRed,
            LogLevel.Action => Brushes.LightGreen,
            LogLevel.Detail => Brushes.Gray,
            _ => Brushes.White
        };
    }
}
