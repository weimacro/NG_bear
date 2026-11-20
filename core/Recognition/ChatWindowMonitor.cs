using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using OpenCvSharp;
using System.Drawing;
using Rect = OpenCvSharp.Rect;

namespace NG_bear.core.Recognition
{
    /// <summary>聊天窗口的原始识别结果。</summary>
    public enum ChatWindowState
    {
        Unknown = 0,
        Open,
        Closed,
    }

    /// <summary>
    /// 独立识别聊天窗口开 / 关状态，只负责输出状态，不直接控制 HUD 或游戏输入。
    /// 两模板都未命中时保持最后一次有效状态；离开世界内或停止时复位为 Unknown。
    /// </summary>
    public sealed class ChatWindowMonitor : IDisposable
    {
        public const int IntervalMs = 50;
        public const int MultiScaleFallbackMs = 1500;
        private static readonly double[] FallbackScales = { 0.85, 1.15, 1.35 };

        private readonly StateTemplate _chatOpen;
        private readonly StateTemplate _chatClosed;
        private readonly Func<GameState> _gameStateProvider;
        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _capture;
        private readonly ITemplateMatcher _matcher;
        private readonly ILogService _logService;
        private readonly TimeProvider _timeProvider;

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private int _currentState;
        private long _lastScaleFallbackAt;
        private long _lastErrorLogAt;
        private bool _disposed;

        public ChatWindowMonitor(
            StateTemplate chatOpen,
            StateTemplate chatClosed,
            Func<GameState> gameStateProvider,
            IWindowManager windowManager,
            IScreenCapture capture,
            ITemplateMatcher matcher,
            ILogService logService,
            TimeProvider? timeProvider = null)
        {
            _chatOpen = chatOpen;
            _chatClosed = chatClosed;
            _gameStateProvider = gameStateProvider;
            _windowManager = windowManager;
            _capture = capture;
            _matcher = matcher;
            _logService = logService;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        /// <summary>由 HudManager 提供当前跟踪窗口，使识别器不必订阅其它组件。</summary>
        public Func<IntPtr> WindowProvider { get; set; } = () => IntPtr.Zero;

        /// <summary>最后一次有效状态；原始识别 Unknown 不会覆盖它。</summary>
        public ChatWindowState CurrentState => (ChatWindowState)Volatile.Read(ref _currentState);

        /// <summary>仅在有效状态改变或离开世界内复位时触发，运行在识别线程。</summary>
        public event Action<ChatWindowState>? Changed;

        public void Start()
        {
            if (_disposed || _cts != null)
                return;

            _lastScaleFallbackAt = _timeProvider.GetTimestamp();
            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => RunAsync(_cts.Token));
        }

        public void Stop()
        {
            CancellationTokenSource? cts = _cts;
            _cts = null;
            _loopTask = null;
            cts?.Cancel();
            Apply(ChatWindowState.Unknown);
        }

        private async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    Tick();
                }
                catch (Exception ex)
                {
                    long now = Environment.TickCount64;
                    if (now - _lastErrorLogAt > 1000)
                    {
                        _lastErrorLogAt = now;
                        _logService.Error("聊天检测", ex.Message);
                    }
                }

                try
                {
                    await Task.Delay(IntervalMs, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private void Tick()
        {
            IntPtr hwnd = WindowProvider();
            if (hwnd == IntPtr.Zero || _gameStateProvider() != GameState.InWorld)
            {
                Apply(ChatWindowState.Unknown);
                return;
            }

            // 切出游戏只是没有新结论，不能在这里覆盖切出前的状态。
            if (!_windowManager.IsForeground(hwnd) || _windowManager.IsWindowMinimized(hwnd))
                return;

            using Mat frame = _capture.Capture(hwnd);
            if (frame.Empty())
                return;

            MatchResult open = Find(frame, _chatOpen, 1.0);
            MatchResult closed = Find(frame, _chatClosed, 1.0);
            ChatWindowState next = ResolveState(open, closed);

            long now = _timeProvider.GetTimestamp();
            if (next == ChatWindowState.Unknown
                && _timeProvider.GetElapsedTime(_lastScaleFallbackAt, now).TotalMilliseconds >= MultiScaleFallbackMs)
            {
                _lastScaleFallbackAt = now;
                foreach (double scale in FallbackScales)
                {
                    open = Better(open, Find(frame, _chatOpen, scale));
                    closed = Better(closed, Find(frame, _chatClosed, scale));
                }
                next = ResolveState(open, closed);
            }

            if (next != ChatWindowState.Unknown)
            {
                // 有效命中会中断持续未命中计时，下一次遮挡重新等待完整兜底间隔。
                _lastScaleFallbackAt = now;
                Apply(next, open.Confidence, closed.Confidence);
            }
        }

        /// <summary>同一帧的两份结果必须一起判定，避免两个独立布尔回调产生中间态。</summary>
        public static ChatWindowState ResolveState(MatchResult open, MatchResult closed)
        {
            if (open.IsFound && closed.IsFound)
            {
                if (open.Confidence == closed.Confidence)
                    return ChatWindowState.Unknown;
                return open.Confidence > closed.Confidence
                    ? ChatWindowState.Open
                    : ChatWindowState.Closed;
            }

            if (open.IsFound)
                return ChatWindowState.Open;
            if (closed.IsFound)
                return ChatWindowState.Closed;
            return ChatWindowState.Unknown;
        }

        private MatchResult Find(Mat frame, StateTemplate template, double scale)
        {
            if (template.Roi is not RectangleF relative)
                return FindAtScale(frame, template, scale);

            int x = Math.Clamp((int)(frame.Width * relative.X), 0, frame.Width);
            int y = Math.Clamp((int)(frame.Height * relative.Y), 0, frame.Height);
            int width = Math.Clamp((int)(frame.Width * relative.Width), 0, frame.Width - x);
            int height = Math.Clamp((int)(frame.Height * relative.Height), 0, frame.Height - y);
            if (width <= 0 || height <= 0)
                return new MatchResult();

            using var search = new Mat(frame, new Rect(x, y, width, height));
            return FindAtScale(search, template, scale);
        }

        private MatchResult FindAtScale(Mat search, StateTemplate template, double scale)
        {
            if (scale == 1.0)
                return _matcher.Find(search, template.Image, template.Threshold);

            var size = new OpenCvSharp.Size(
                Math.Max(1, (int)Math.Round(template.Image.Width * scale)),
                Math.Max(1, (int)Math.Round(template.Image.Height * scale)));
            using var scaled = new Mat();
            Cv2.Resize(template.Image, scaled, size, 0, 0, InterpolationFlags.Linear);
            return _matcher.Find(search, scaled, template.Threshold);
        }

        private static MatchResult Better(MatchResult current, MatchResult candidate)
            => candidate.Confidence > current.Confidence ? candidate : current;

        private void Apply(
            ChatWindowState next,
            double? openConfidence = null,
            double? closedConfidence = null)
        {
            ChatWindowState previous = CurrentState;
            if (previous == next)
                return;

            Volatile.Write(ref _currentState, (int)next);
            string confidences = openConfidence.HasValue && closedConfidence.HasValue
                ? $" open={openConfidence.Value:0.000} closed={closedConfidence.Value:0.000}"
                : "";
            _logService.Detail("聊天检测", $"state={next}{confidences}");
            Changed?.Invoke(next);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            Stop();
            _disposed = true;
            _chatOpen.Image.Dispose();
            _chatClosed.Image.Dispose();
        }
    }
}
