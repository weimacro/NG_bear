using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;

namespace NG_bear.core.Logging
{
    public class LogService : ILogService
    {
        // 日志 HUD 是常驻的，跑久了不能无限涨，内存里只保留最近 200 条
        private const int MaxEntries = 200;

        // 本地日志文件只保留最近 7 天（含今天）
        private const int RetentionDays = 7;

        private readonly string _logDirectory;
        private readonly object _fileLock = new();

        // 当前日志文件对应的日期：跨天时换新文件，顺手清一次过期日志
        private DateTime _currentDate = DateTime.MinValue;
        private bool _fileLoggingAvailable;

        public ObservableCollection<LogEntry> Logs { get; } = new();

        public event Action? LogAdded;

        public LogService(string logDirectory)
        {
            _logDirectory = logDirectory;

            try
            {
                Directory.CreateDirectory(_logDirectory);
                _fileLoggingAvailable = true;
                _currentDate = DateTime.Today;
                CleanupOldLogs();
            }
            catch (Exception ex)
            {
                // 目录建不出来（权限/磁盘）不影响主流程，只是不落文件
                System.Diagnostics.Debug.WriteLine($"[LogService] 日志目录不可用: {ex.Message}");
            }
        }

        public void Log(LogLevel level, string module, string message)
        {
            // 写日志的可能是状态机、账号切换这些后台线程，
            // 而 ObservableCollection 只能在 UI 线程修改，这里统一切回 UI 线程
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.Invoke(() => Append(level, module, message));
            else
                Append(level, module, message);

            // 依然保留 VS 输出，没开日志 HUD 时也能排查
            System.Diagnostics.Debug.WriteLine($"[{module}] {message}");
        }

        private void Append(LogLevel level, string module, string message)
        {
            if (Logs.Count >= MaxEntries)
                Logs.RemoveAt(0);

            var entry = new LogEntry { Level = level, Module = module, Message = message };
            Logs.Add(entry);

            WriteToFile(entry);

            LogAdded?.Invoke();
        }

        /// <summary>
        /// 追加写入当天的本地日志文件（按天分文件，方便按日期清理）
        /// </summary>
        private void WriteToFile(LogEntry entry)
        {
            if (!_fileLoggingAvailable) return;

            try
            {
                lock (_fileLock)
                {
                    if (entry.Timestamp.Date != _currentDate)
                    {
                        _currentDate = entry.Timestamp.Date;
                        CleanupOldLogs();
                    }

                    var path = Path.Combine(_logDirectory, $"{entry.Timestamp:yyyy-MM-dd}.log");
                    File.AppendAllText(path,
                        $"[{entry.Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{entry.Module}] {entry.Message}{Environment.NewLine}");
                }
            }
            catch (Exception ex)
            {
                // 文件被占用/磁盘满等情况不能影响主流程，日志 HUD 照常显示
                System.Diagnostics.Debug.WriteLine($"[LogService] 写入日志文件失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 删掉超过保留期的日志文件（文件名就是日期）
        /// </summary>
        private void CleanupOldLogs()
        {
            try
            {
                var keepFrom = DateTime.Today.AddDays(-(RetentionDays - 1));

                foreach (var file in Directory.GetFiles(_logDirectory, "*.log"))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (!DateTime.TryParseExact(name, "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var date))
                        continue;   // 不是按日期命名的文件不动

                    if (date < keepFrom)
                        File.Delete(file);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[LogService] 清理过期日志失败: {ex.Message}");
            }
        }

        public void Info(string module, string message) => Log(LogLevel.Info, module, message);
        public void Action(string module, string message) => Log(LogLevel.Action, module, message);
        public void Warning(string module, string message) => Log(LogLevel.Warning, module, message);
        public void Error(string module, string message) => Log(LogLevel.Error, module, message);
    }
}
