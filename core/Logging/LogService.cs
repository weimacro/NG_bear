using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace NG_bear.core.Logging
{
    /// <summary>
    /// 日志服务：界面只保留最近 200 条，文件按「日期 × 分类」分文件、保留 7 天。
    ///
    /// 落盘不在调用线程做：识别循环 50ms 一次 Detail 日志，同步 AppendAllText + 全局锁
    /// 会把几条识别线程串行化。现在只入队，由单独的后台线程顺序写文件。
    /// 退出时 Dispose 会 flush 队列，最后几条日志不会丢。
    /// </summary>
    public class LogService : ILogService, IDisposable
    {
        // 日志 HUD 是常驻的，跑久了不能无限涨，内存里只保留最近 200 条
        private const int MaxEntries = 200;

        // 本地日志文件只保留最近 7 天（含今天）
        private const int RetentionDays = 7;

        private string _logDirectory;
        private readonly object _fileLock = new();

        // 后台写盘队列：调用线程只入队，不碰磁盘
        private readonly BlockingCollection<LogEntry> _pending =
            new(new ConcurrentQueue<LogEntry>());
        private readonly Task _writerTask;

        // 当前日志文件对应的日期：跨天时换新文件，顺手清一次过期日志
        private DateTime _currentDate = DateTime.MinValue;
        private bool _fileLoggingAvailable;

        // 日志文件出问题（权限 / 磁盘满 / 被占用）时记下原因：
        // 只在第一次出问题时往界面上提示一次，避免每条日志都重复报
        private string? _fileError;
        private bool _fileErrorReported;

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
                // 目录建不出来（权限/磁盘）：退到临时目录，至少别让排查线索全丢
                _fileError = $"日志目录不可用（{ex.Message}）";
                try
                {
                    string fallback = Path.Combine(Path.GetTempPath(), "NG_bear_logs");
                    Directory.CreateDirectory(fallback);
                    _logDirectory = fallback;
                    _fileLoggingAvailable = true;
                    _currentDate = DateTime.Today;
                    _fileError += $"；已改用临时目录 {fallback}";
                    CleanupOldLogs();
                }
                catch
                {
                    _fileLoggingAvailable = false;
                    _fileError += "；临时目录也不可用，日志只显示在界面";
                }
            }

            // 启动后台写盘线程：初始那条「日志已启动」也走队列，保证顺序
            _writerTask = Task.Run(WriterLoop);

            // 启动就写一条：以后排查「日志到底有没有落盘」不用再猜
            if (_fileLoggingAvailable)
            {
                WriteToFile(new LogEntry
                {
                    Level = LogLevel.Info,
                    Module = "日志",
                    Message = $"日志已启动：{_logDirectory}"
                });
            }

            // 日志文件如果出过问题，先补一条界面提示（只提示一次）
            ReportFileErrorOnce();
        }

        public void Log(LogLevel level, string module, string message)
        {
            var entry = new LogEntry { Level = level, Module = module, Message = message };

            // 文件必须先写：Detail 级别只在文件里保留，界面看不到
            WriteToFile(entry);

            if (level == LogLevel.Detail)
                return;

            // 坐标轮询是实时状态，只在文件里留痕，不占用日志 HUD
            if (module == "坐标")
                return;

            // 写日志的可能是状态机、账号切换这些后台线程，
            // 而 ObservableCollection 只能在 UI 线程修改，这里统一切回 UI 线程
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.Invoke(() => AddToUi(entry));
            else
                AddToUi(entry);

            // 依然保留 VS 输出，没开日志 HUD 时也能排查
            System.Diagnostics.Debug.WriteLine($"[{module}] {message}");
        }

        private void AddToUi(LogEntry entry)
        {
            if (Logs.Count >= MaxEntries)
                Logs.RemoveAt(0);

            Logs.Add(entry);
            LogAdded?.Invoke();
        }

        // ===== 日志分文件 =====
        // 状态机 / HUD 的识别日志量大且只在开发排查时看；
        // 主日志只留任务执行（导航 / 账号切换 / 多开这类），日常使用看这个。
        // 文件名：yyyy-MM-dd_{分类}.log
        private static string ResolveCategory(string module) => module switch
        {
            "状态机" or "HUD" or "聊天检测" or "控制台" or "坐标" or "坐标耗时" => "state_hud",
            _ => "main",
        };

        /// <summary>
        /// 把一条日志交给后台写盘线程。调用线程只入队，不碰磁盘，避免高频 Detail 日志串行化识别循环。
        /// </summary>
        private void WriteToFile(LogEntry entry)
        {
            if (!_fileLoggingAvailable)
            {
                _fileError ??= "日志文件不可用";
                ReportFileErrorOnce();
                return;
            }

            try
            {
                _pending.Add(entry);
            }
            catch (InvalidOperationException)
            {
                // 队列已 CompleteAdding（正在退出）：最后几条直接丢，不阻塞退出
            }
        }

        private void WriterLoop()
        {
            foreach (LogEntry entry in _pending.GetConsumingEnumerable())
            {
                try
                {
                    WriteEntryToDisk(entry);
                }
                catch (Exception ex)
                {
                    // 文件被占用/磁盘满等情况不能影响主流程，日志 HUD 照常显示
                    _fileError ??= $"写入日志文件失败：{ex.Message}";
                    ReportFileErrorOnce();
                    System.Diagnostics.Debug.WriteLine($"[LogService] 写入日志文件失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 追加写入当天的分类日志文件（按天 × 分类分文件，方便按日期清理）。
        /// 只在后台写盘线程调用，_fileLock 保证与跨天清理互斥。
        /// </summary>
        private void WriteEntryToDisk(LogEntry entry)
        {
            lock (_fileLock)
            {
                if (entry.Timestamp.Date != _currentDate)
                {
                    _currentDate = entry.Timestamp.Date;
                    CleanupOldLogs();
                }

                var path = Path.Combine(_logDirectory,
                    $"{entry.Timestamp:yyyy-MM-dd}_{ResolveCategory(entry.Module)}.log");
                File.AppendAllText(path,
                    $"[{entry.Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{entry.Module}] {entry.Message}{Environment.NewLine}");
            }
        }

        /// <summary>日志文件出问题时在界面提示一次（只提示一次，不刷屏）</summary>
        private void ReportFileErrorOnce()
        {
            if (_fileErrorReported || _fileError == null)
                return;

            _fileErrorReported = true;
            var entry = new LogEntry
            {
                Level = LogLevel.Warning,
                Module = "日志",
                Message = _fileError
            };

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.BeginInvoke(new Action(() => AddToUi(entry)));
            else
                AddToUi(entry);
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
                    // 新格式 yyyy-MM-dd_分类；兼容旧格式 yyyy-MM-dd（前 10 位就是日期）
                    if (name.Length < 10
                        || !DateTime.TryParseExact(name.Substring(0, 10), "yyyy-MM-dd",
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
        public void Detail(string module, string message) => Log(LogLevel.Detail, module, message);

        /// <summary>退出时先把队列里剩下的日志写完再释放。</summary>
        public void Dispose()
        {
            try
            {
                _pending.CompleteAdding();
                // 磁盘慢时最多等 1 秒，不能因为日志拖住程序退出
                _writerTask.Wait(1000);
            }
            catch
            {
                // 退出路径上的异常一律忽略
            }
            finally
            {
                _pending.Dispose();
            }
        }
    }
}
