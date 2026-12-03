using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Window;
using OpenCvSharp;
namespace NG_bear.core.Platform
{
    /// <summary>
    /// 单帧总线：唯一执行截图的地方，按固定节奏产生「最新一帧」，各识别器只读不截。
    ///
    /// 以前状态机 / 登录识别 / 聊天识别各自实现「判窗口 → 判前台 → 截图 → 判空帧」，
    /// 同一时刻最多会有几路重复取图。现在只有本类碰 IScreenCapture：
    ///   - 只有「跟踪窗口存在、未最小化、在前台」时才截图，其余时间不产生新帧；
    ///   - 帧按租约借出（FrameLease），释放后 hub 才回收旧帧，识别线程不会用到已释放的 Mat；
    ///   - 识别器用 Acquire(maxAgeMs) 取最近一帧，过旧就当这轮没画面。
    /// </summary>
    public sealed class FrameHub : IFrameProvider, IDisposable
    {
        public const int CaptureIntervalMs = 50;

        // 异常日志节流：截图失败时不要每 50ms 刷一条
        private const int ErrorLogIntervalMs = 1000;

        private readonly IWindowTarget _target;
        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _capture;
        private readonly ILogService _logService;
        private readonly CaptureSettings? _settings;
        private readonly object _sync = new();

        private Frame? _latest;
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private long _sequence;
        private long _lastErrorLogAt;
        private bool _disposed;

        public FrameHub(
            IWindowTarget target,
            IWindowManager windowManager,
            IScreenCapture capture,
            ILogService logService,
            CaptureSettings? settings = null)
        {
            _target = target;
            _windowManager = windowManager;
            _capture = capture;
            _logService = logService;
            _settings = settings;
        }

        /// <summary>当前截图间隔：设置页修改后下一轮循环立即生效。</summary>
        private int CurrentIntervalMs => _settings?.IntervalMs ?? CaptureIntervalMs;

        /// <summary>是否已经在产生帧。</summary>
        public bool IsRunning
        {
            get { lock (_sync) return _cts != null; }
        }

        public void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            lock (_sync)
            {
                if (_cts != null) return;

                var cts = new CancellationTokenSource();
                _cts = cts;
                _loopTask = Task.Run(() => CaptureLoopAsync(cts.Token));
            }
        }

        public void Stop()
        {
            CancellationTokenSource? cts;
            Task? task;

            lock (_sync)
            {
                cts = _cts;
                task = _loopTask;
                _cts = null;
                _loopTask = null;
            }

            if (cts == null) return;

            try { cts.Cancel(); } catch { /* 取消失败不影响停止 */ }
            try { task?.Wait(500); } catch { /* 超时后循环自行退出 */ }

            lock (_sync)
            {
                DisposeLatestLocked();
            }
        }

        public FrameLease Acquire(int maxAgeMs)
        {
            lock (_sync)
            {
                Frame? frame = _latest;
                if (frame == null || frame.Retired) return default;

                long age = Environment.TickCount64 - frame.TimestampMs;
                if (age > maxAgeMs) return default;

                frame.Refs++;
                return new FrameLease(
                    frame.Image, frame.Hwnd, frame.Sequence, frame.TimestampMs,
                    () => Release(frame));
            }
        }

        private void Release(Frame frame)
        {
            lock (_sync)
            {
                frame.Refs--;
                if (frame.Retired && frame.Refs <= 0)
                    frame.Image.Dispose();
            }
        }

        private async Task CaptureLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    PublishIfPossible();
                }
                catch (Exception ex)
                {
                    long now = Environment.TickCount64;
                    if (now - _lastErrorLogAt >= ErrorLogIntervalMs)
                    {
                        _lastErrorLogAt = now;
                        _logService.Error("画面", $"截图失败：{ex.Message}");
                    }
                }

                try
                {
                    await Task.Delay(CurrentIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private void PublishIfPossible()
        {
            IntPtr hwnd = _target.Current;
            if (hwnd == IntPtr.Zero
                || _windowManager.IsWindowMinimized(hwnd)
                || !_windowManager.IsForeground(hwnd))
            {
                return;
            }

            Mat frame = _capture.Capture(hwnd);
            if (frame.Empty())
            {
                frame.Dispose();
                return;
            }

            lock (_sync)
            {
                DisposeLatestLocked();

                _latest = new Frame
                {
                    Image = frame,
                    Hwnd = hwnd,
                    Sequence = ++_sequence,
                    TimestampMs = Environment.TickCount64,
                };
            }
        }

        /// <summary>把当前最新帧标记为退役；没有租约在用时立刻释放。调用方必须持有 _sync。</summary>
        private void DisposeLatestLocked()
        {
            Frame? latest = _latest;
            _latest = null;
            if (latest == null) return;

            latest.Retired = true;
            if (latest.Refs <= 0)
                latest.Image.Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _disposed = true;
        }

        private sealed class Frame
        {
            public required Mat Image { get; init; }
            public IntPtr Hwnd { get; init; }
            public long Sequence { get; init; }
            public long TimestampMs { get; init; }
            public int Refs { get; set; }
            public bool Retired { get; set; }
        }
    }
}
