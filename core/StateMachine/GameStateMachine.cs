using NG_bear.core.Logging;
using NG_bear.core.Platform;
using NG_bear.core.Recognition;
using NG_bear.core.Vision;
using OpenCvSharp;

namespace NG_bear.core.StateMachine
{
    /// <summary>
    /// 游戏状态与能力中心。
    ///
    /// 长线始终以 300ms 周期从全部状态模板中确定当前状态；
    /// 状态确定后，短线以 50ms 周期只运行该状态配置的模板。
    /// 本类不订阅或控制任何功能模块，只提供状态与 CanExecute 查询。
    /// </summary>
    public sealed class GameStateMachine : IGameStateGate, IDisposable
    {
        public const int LongLineIntervalMs = 300;
        public const int ShortLineIntervalMs = 50;

        private readonly IReadOnlyList<StateDefinition> _definitions;
        private readonly IReadOnlyDictionary<GameState, StateDefinition> _definitionsByState;
        private readonly IFrameProvider _frames;
        private readonly ITemplateMatcher _matcher;
        private readonly ILogService _logService;
        private readonly ScaledTemplateCache _scaledTemplates = new();

        // 状态确认：进入新状态连续 3 轮（900ms），退出到 Unknown 连续 5 轮（1.5s），避免抖动
        private readonly StateConfirmation _confirmation = new(enterFrames: 3, exitFrames: 5);

        // 画面允许的最大陈旧度：FrameHub 每 50ms 产一帧，200ms 足够覆盖调度抖动
        private const int FrameMaxAgeMs = 200;


        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private int _currentState;
        private string? _currentDetail;
        private long _lastPixelLogAt;
        private bool _disposed;

        public GameStateMachine(
            IEnumerable<StateDefinition> definitions,
            IFrameProvider frames,
            ITemplateMatcher matcher,
            ILogService logService)
        {
            _definitions = definitions.ToArray();
            if (_definitions.Count == 0)
                throw new ArgumentException("至少需要一个状态定义", nameof(definitions));
            if (_definitions.Select(d => d.State).Distinct().Count() != _definitions.Count)
                throw new ArgumentException("状态定义不能重复", nameof(definitions));

            _definitionsByState = _definitions.ToDictionary(d => d.State);
            _frames = frames;
            _matcher = matcher;
            _logService = logService;
        }

        /// <summary>当前由长线确定的状态；功能模块执行前应查询能力而不是自行推断画面。</summary>
        public GameState CurrentState => (GameState)Volatile.Read(ref _currentState);

        /// <summary>当前状态内最近一次短线命中的模板 Id；没有细节命中时为 null。</summary>
        public string? CurrentDetail => Volatile.Read(ref _currentDetail);

        /// <summary>唯一的功能门控入口：Unknown 状态默认禁止全部功能。</summary>
        public bool CanExecute(GameCapability capability)
        {
            GameState state = CurrentState;
            return state != GameState.Unknown
                && _definitionsByState.TryGetValue(state, out StateDefinition? definition)
                && definition.Allows(capability);
        }

        /// <summary>
        /// 启动长短线调度。状态机只维护状态与能力，不控制任何功能模块。
        /// </summary>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cts != null) return;

            PublishState(GameState.Unknown, null);
            _confirmation.Reset(GameState.Unknown);
            var cts = new CancellationTokenSource();
            _cts = cts;
            _loopTask = Task.Run(() => LoopAsync(cts.Token));
            _logService.Info("状态机", "调度已启动：长线 300ms，当前状态短线 50ms");
        }

        public void Stop()
        {
            CancellationTokenSource? cts = _cts;
            if (cts == null) return;

            _cts = null;
            Task? task = _loopTask;
            _loopTask = null;

            try { cts.Cancel(); } catch { /* 取消过程中的异常不影响停止 */ }
            try { task?.Wait(1500); } catch { /* 超时后由后台循环自行退出 */ }
            if (task == null || task.IsCompleted) cts.Dispose();

            PublishState(GameState.Unknown, null);
            _logService.Info("状态机", "调度已停止");
        }

        private async Task LoopAsync(CancellationToken token)
        {
            long nextLongAt = Environment.TickCount64;
            long nextShortAt = long.MaxValue;
            long lastErrorAt = long.MinValue;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    long now = Environment.TickCount64;
                    bool longDue = now >= nextLongAt;
                    bool shortDue = CurrentState != GameState.Unknown && now >= nextShortAt;

                    if (!longDue && !shortDue)
                    {
                        long nextAt = CurrentState == GameState.Unknown
                            ? nextLongAt
                            : Math.Min(nextLongAt, nextShortAt);
                        int delay = (int)Math.Clamp(nextAt - now, 1, ShortLineIntervalMs);
                        await Task.Delay(delay, token).ConfigureAwait(false);
                        continue;
                    }

                    // 画面由 FrameHub 统一采集：这里只借最近一帧。
                    // 窗口不可见 / 太旧时拿不到有效租约，就当这一轮没画面，不推进到期点。
                    using FrameLease lease = _frames.Acquire(FrameMaxAgeMs);
                    if (!lease.IsValid)
                    {
                        await Task.Delay(ShortLineIntervalMs, token).ConfigureAwait(false);
                        continue;
                    }

                    Mat frame = lease.Image;

                    // RunLongLine / RunShortLine 都是「一轮内把该跑的模板全部匹配完」才返回，
                    // 因此间隔从整轮结束时刻开始计，而不是从本轮开始时刻计
                    if (longDue)
                    {
                        RunLongLine(frame);
                        long afterLong = Environment.TickCount64;
                        nextLongAt = afterLong + LongLineIntervalMs;
                        nextShortAt = afterLong;
                    }

                    // 长线确定状态后可以在同一帧立即跑短线；Unknown 时短线完全停止
                    if (CurrentState != GameState.Unknown && (longDue || shortDue))
                    {
                        RunShortLine(frame, CurrentState);
                        nextShortAt = Environment.TickCount64 + ShortLineIntervalMs;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    long now = Environment.TickCount64;
                    if (now - lastErrorAt >= 1000)
                    {
                        lastErrorAt = now;
                        _logService.Error("状态机", $"识别循环异常：{ex.Message}");
                    }

                    try
                    {
                        await Task.Delay(ShortLineIntervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }

        /// <summary>长线每轮都评估全部状态，按最高置信度选择一个归属。</summary>
        private void RunLongLine(Mat frame)
        {
            StateDefinition? bestDefinition = null;
            string? bestDetailId = null;
            double bestConfidence = double.MinValue;
            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;

            foreach (StateDefinition definition in _definitions)
            {
                foreach (StateTemplate template in definition.LongLine)
                {
                    MatchResult match = Find(frame, template, scale);
                    if (!match.IsFound || match.Confidence <= bestConfidence) continue;

                    bestDefinition = definition;
                    bestDetailId = template.Id;
                    bestConfidence = match.Confidence;
                }

                foreach (StatePixelProbe probe in definition.LongLinePixels)
                {
                    double ratio = BrightRatio(frame, probe);
                    if (ratio < probe.MinBrightRatio) continue;

                    // 像素证据不依赖模板文件，给固定高置信度
                    const double pixelConfidence = 0.95;
                    if (pixelConfidence <= bestConfidence) continue;

                    bestDefinition = definition;
                    bestDetailId = probe.Id;
                    bestConfidence = pixelConfidence;

                    long now = Environment.TickCount64;
                    if (now - _lastPixelLogAt >= 1000)
                    {
                        _lastPixelLogAt = now;
                        _logService.Detail("状态机",
                            $"像素探针 {probe.Id}：亮像素 {ratio:P1}（阈值 {probe.MinBrightRatio:P1}）");
                    }
                }
            }

            GameState resolved = bestDefinition?.State ?? GameState.Unknown;

            // 单帧观察值不能直接改状态：经确认器去抖后，只有稳定切换才发布
            GameState? stable = _confirmation.Observe(resolved);
            if (stable.HasValue)
                PublishState(stable.Value, bestDetailId);
        }

        /// <summary>短线只评估当前状态；它只更新细节，不反向修改长线状态。</summary>
        private void RunShortLine(Mat frame, GameState state)
        {
            StateDefinition definition = _definitionsByState[state];
            StateTemplate? bestTemplate = null;
            double bestConfidence = double.MinValue;
            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;

            foreach (StateTemplate template in definition.ShortLine)
            {
                MatchResult match = Find(frame, template, scale);
                if (!match.IsFound || match.Confidence <= bestConfidence) continue;

                bestTemplate = template;
                bestConfidence = match.Confidence;
            }

            string? detail = bestTemplate?.Id;
            if (detail == CurrentDetail) return;

            Volatile.Write(ref _currentDetail, detail);
            _logService.Detail("状态机",
                $"状态细节：{state} / {detail ?? "无匹配"}");
        }

        private void PublishState(GameState state, string? initialDetail)
        {
            GameState previous = (GameState)Interlocked.Exchange(ref _currentState, (int)state);
            if (previous == state) return;

            Volatile.Write(ref _currentDetail, state == GameState.Unknown ? null : initialDetail);
            _logService.Info("状态机", $"状态：{previous} → {state}");
        }

        private MatchResult Find(Mat frame, StateTemplate template, double scale)
            => template.ScaleMode switch
            {
                TemplateScaleMode.Runtime => RoiMatcher.Find(
                    frame, template.Image, template.Roi, template.Threshold,
                    scale, _matcher, _scaledTemplates),
                TemplateScaleMode.Normalized => RoiMatcher.FindNormalized(
                    frame, template.Image, template.Roi, template.Threshold,
                    scale, _matcher),
                _ => RoiMatcher.Find(frame, template.Image, template.Roi, template.Threshold, _matcher),
            };

        /// <summary>固定 ROI 内亮度 ≥ 阈值的像素占比（fps/ping 白色文字）。</summary>
        private static double BrightRatio(Mat frame, StatePixelProbe probe)
        {
            var roi = probe.Roi;
            int x = Math.Clamp((int)(roi.X * frame.Width), 0, frame.Width - 1);
            int y = Math.Clamp((int)(roi.Y * frame.Height), 0, frame.Height - 1);
            int w = Math.Min(Math.Max(1, (int)(roi.Width * frame.Width)), frame.Width - x);
            int h = Math.Min(Math.Max(1, (int)(roi.Height * frame.Height)), frame.Height - y);

            using var sub = new Mat(frame, new Rect(x, y, w, h));
            using var gray = new Mat();
            Cv2.CvtColor(sub, gray, ColorConversionCodes.BGR2GRAY);
            using var mask = new Mat();
            Cv2.Threshold(gray, mask, probe.Brightness, 255, ThresholdTypes.Binary);

            return Cv2.CountNonZero(mask) / (double)(w * h);
        }


        public void Dispose()
        {
            Stop();
            if (_disposed) return;
            _disposed = true;

            // 模板图归 TemplateStore 统一持有与释放：状态机只借用，不负责 Dispose
            _scaledTemplates.Dispose();
        }
    }
}
