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
    /// 它不依赖状态机，任何界面都按模板实时给结论：
    ///   - 先找「关闭图标」（固定左下 ROI，成本最低）；命中就判定聊天关闭，
    ///     **此时不执行 chat_open 扫描**，避免关闭状态下的无效识别；
    ///   - 关闭图标没命中时，才去找 chat_open：
    ///       1. 没有历史位置 → 全图扫描；
    ///       2. 有历史位置 → 只在「上次命中位置 ± 模板尺寸余量」的局部 ROI 里扫（聊天窗可以移动）；
    ///       3. 局部 ROI 连续 3 次没找到 → 丢弃历史位置，立即回退全图扫描。
    /// 两类模板都连续 6 帧（300ms）无匹配才把状态复位 Unknown。
    /// </summary>
    public sealed class ChatWindowMonitor : IDisposable
    {
        public const int IntervalMs = 50;
        public const int MultiScaleFallbackMs = 1500;

        // 连续多少帧「两个模板都没命中」才把状态复位成 Unknown：
        // 50ms × 6 = 300ms，既能过滤瞬时遮挡，又保证聊天打开/关闭时 HUD 及时响应。
        public const int UnknownAfterMisses = 6;

        // chat_open 局部 ROI 连续失败多少次后丢弃历史位置、重新全图扫描
        public const int OpenRoiMissesBeforeFullScan = 3;

        // 局部 ROI 的余量 = 模板尺寸 × 该系数（容忍聊天窗口小幅拖动）
        public const int OpenSearchPaddingFactor = 2;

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

        // chat_open 上次命中的位置（整帧像素坐标）；null 表示下次要全图扫描
        private Rectangle? _chatOpenBounds;
        private int _chatOpenMisses;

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
            _chatOpenBounds = null;
            _chatOpenMisses = 0;
            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => RunAsync(_cts.Token));
        }

        public void Stop()
        {
            CancellationTokenSource? cts = _cts;
            _cts = null;
            _loopTask = null;
            cts?.Cancel();

            _chatOpenBounds = null;
            _chatOpenMisses = 0;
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
            long now = _timeProvider.GetTimestamp();

            // 1) 先找关闭图标（固定左下 ROI，成本最低）
            MatchResult closed = Find(frame, _chatClosed, 1.0);
            if (closed.IsFound)
            {
                // 聊天窗关闭：不执行 chat_open 扫描（无效识别限制），也重置无匹配计数
                _missStreak = 0;
                _chatOpenMisses = 0;
                _lastScaleFallbackAt = now;
                Apply(ChatWindowState.Closed, null, closed.Confidence);
                return;
            }

            // 2) 关闭图标没命中：才去找 chat_open（全图首扫 / 命中后局部 ROI / 连续 3 次失败回退全图）
            MatchResult open = FindChatOpen(frame, 1.0);
            if (open.IsFound)
            {
                _missStreak = 0;
                _lastScaleFallbackAt = now;
                Apply(ChatWindowState.Open, open.Confidence, null);
                return;
            }

            // 3) 两者都没命中：隔一段时间做一次多尺度兜底（应对 UI 缩放变化）
            if (_timeProvider.GetElapsedTime(_lastScaleFallbackAt, now).TotalMilliseconds >= MultiScaleFallbackMs)
            {
                _lastScaleFallbackAt = now;
                foreach (double scale in FallbackScales)
                {
                    closed = Better(closed, Find(frame, _chatClosed, scale));
                    open = Better(open, FindChatOpen(frame, scale));
                }
            }

            ChatWindowState next = ResolveState(open, closed);
            if (next != ChatWindowState.Unknown)
            {
                _missStreak = 0;
                Apply(next, open.Confidence, closed.Confidence);
                return;
            }

            // 两模板都没命中：短时间遮挡保持原状态；连续多帧无匹配才复位（HUD 随之隐藏）
            _missStreak++;
            if (_missStreak >= UnknownAfterMisses)
                Apply(ChatWindowState.Unknown);
        }

        /// <summary>
        /// chat_open 的定位：优先用上次命中位置附近的局部 ROI；连续 3 次失败丢弃 ROI 回退全图。
        /// </summary>
        private MatchResult FindChatOpen(Mat frame, double scale)
        {
            if (_chatOpenBounds is Rectangle bounds)
            {
                Rectangle searchRect = ExpandSearchRect(frame, bounds);
                using Mat? search = RoiMatcher.CropPixels(frame, searchRect, out int offsetX, out int offsetY);
                if (search != null && !search.Empty())
                {
                    MatchResult hit = FindScaled(search, _chatOpen, scale);
                    if (hit.IsFound)
                    {
                        _chatOpenBounds = GetBounds(frame, hit, scale, offsetX, offsetY);
                        _chatOpenMisses = 0;
                        hit.X += offsetX;
                        hit.Y += offsetY;
                        return hit;
                    }
                }

                _chatOpenMisses++;
                if (_chatOpenMisses < OpenRoiMissesBeforeFullScan)
                    return new MatchResult();

                // 连续 3 次局部没找到：丢弃旧位置，本帧直接回退全图扫描（少等一帧）
                _chatOpenBounds = null;
                _chatOpenMisses = 0;
            }

            MatchResult full = FindScaled(frame, _chatOpen, scale);
            if (full.IsFound)
                _chatOpenBounds = GetBounds(frame, full, scale, 0, 0);
            return full;
        }

        /// <summary>上次命中位置 ± 模板尺寸余量，并夹到画面内。</summary>
        private Rectangle ExpandSearchRect(Mat frame, Rectangle bounds)
        {
            int padding = Math.Max(_chatOpen.Image.Width, _chatOpen.Image.Height) * OpenSearchPaddingFactor;
            int left = Math.Max(0, bounds.Left - padding);
            int top = Math.Max(0, bounds.Top - padding);
            int right = Math.Min(frame.Width, bounds.Right + padding);
            int bottom = Math.Min(frame.Height, bounds.Bottom + padding);

            if (right <= left || bottom <= top)
                return new Rectangle(0, 0, frame.Width, frame.Height);

            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        /// <summary>命中矩形换算回整帧坐标（模板尺寸按缩放比例还原）。</summary>
        private Rectangle GetBounds(Mat frame, MatchResult hit, double scale, int offsetX, int offsetY)
        {
            int width = Math.Max(1, (int)Math.Round(_chatOpen.Image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(_chatOpen.Image.Height * scale));

            return new Rectangle(
                Math.Clamp(hit.X + offsetX, 0, frame.Width - 1),
                Math.Clamp(hit.Y + offsetY, 0, frame.Height - 1),
                width,
                height);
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
                return FindScaled(frame, template, scale);

            using Mat? search = RoiMatcher.Crop(frame, relative, out _, out _);
            if (search == null || search.Empty())
                return new MatchResult();

            return FindScaled(search, template, scale);
        }

        private MatchResult FindScaled(Mat search, StateTemplate template, double scale)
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
