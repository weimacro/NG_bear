using NG_bear.core.Logging;
using NG_bear.core.Platform;
using NG_bear.core.StateMachine;
using NG_bear.core.Vision;
using OpenCvSharp;
using System.Drawing;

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
    ///
    /// 它不依赖状态机：任何界面都按「聊天模板是否可见」实时给结论。
    /// 短时间遮挡（特效 / 过场）保持最后一次有效状态；连续多帧无匹配（约 300ms）才复位 Unknown。
    /// 日志 HUD 直接订阅本识别器的结果做显隐，不再等状态机慢半拍。
    /// </summary>
    public sealed class ChatWindowMonitor : IDisposable
    {
        public const int IntervalMs = 50;
        public const int MultiScaleFallbackMs = 1500;

        // 连续多少帧「两个模板都没命中」才把状态复位成 Unknown：
        // 50ms × 6 = 300ms，既能过滤瞬时遮挡，又保证聊天打开/关闭时 HUD 及时响应。
        public const int UnknownAfterMisses = 6;

        private static readonly double[] FallbackScales = { 0.85, 1.15, 1.35 };

        private readonly StateTemplate _chatOpen;
        private readonly StateTemplate _chatClosed;
        private readonly IFrameProvider _frames;
        private readonly ITemplateMatcher _matcher;
        private readonly ILogService _logService;
        private readonly TimeProvider _timeProvider;

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private int _currentState;
        private int _missStreak;
        private long _lastScaleFallbackAt;
        private long _lastErrorLogAt;
        private bool _disposed;

        public ChatWindowMonitor(
            StateTemplate chatOpen,
            StateTemplate chatClosed,
            IFrameProvider frames,
            ITemplateMatcher matcher,
            ILogService logService,
            TimeProvider? timeProvider = null)
        {
            _chatOpen = chatOpen;
            _chatClosed = chatClosed;
            _frames = frames;
            _matcher = matcher;
            _logService = logService;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        /// <summary>最后一次有效状态；短时无匹配保持，连续多帧无匹配才复位 Unknown。</summary>
        public ChatWindowState CurrentState => (ChatWindowState)Volatile.Read(ref _currentState);

        /// <summary>有效状态改变时触发，运行在识别线程；HUD 显隐据此实时刷新。</summary>
        public event Action<ChatWindowState>? Changed;

        public void Start()
        {
            if (_disposed || _cts != null)
                return;

            _lastScaleFallbackAt = _timeProvider.GetTimestamp();
            _missStreak = 0;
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
            // 画面由 FrameHub 统一采集：窗口不可见 / 帧太旧时没有租约，不产生新结论，
            // 也不能在这里覆盖切出前的状态。
            using FrameLease lease = _frames.Acquire(200);
            if (!lease.IsValid)
                return;

            Mat frame = lease.Image;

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
                _missStreak = 0;
                _lastScaleFallbackAt = now;
                Apply(next, open.Confidence, closed.Confidence);
                return;
            }

            // 两模板都没命中：短时间遮挡保持原状态；连续多帧无匹配才复位（HUD 随之隐藏）
            _missStreak++;
            if (_missStreak >= UnknownAfterMisses)
                Apply(ChatWindowState.Unknown);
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

            using Mat? search = RoiMatcher.Crop(frame, relative, out _, out _);
            if (search == null || search.Empty())
                return new MatchResult();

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

            // 模板图归 TemplateStore 所有，这里不 Dispose（以前自己解码自己释放，现在共享同一份）
        }
    }
}
