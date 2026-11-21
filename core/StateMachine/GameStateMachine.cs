using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Recognition;
using NG_bear.core.Window;
using OpenCvSharp;
using System.Drawing;
using Rect = OpenCvSharp.Rect;

namespace NG_bear.core.StateMachine
{
    /// <summary>
    /// 游戏状态与能力中心。
    ///
    /// 长线始终以 300ms 周期从全部状态模板中确定当前状态；
    /// 状态确定后，短线以 50ms 周期只运行该状态配置的模板。
    /// 本类不订阅或控制任何功能模块，只提供状态与 CanExecute 查询。
    /// </summary>
    public sealed class GameStateMachine : IDisposable
    {
        public const int LongLineIntervalMs = 300;
        public const int ShortLineIntervalMs = 50;

        private readonly IReadOnlyList<StateDefinition> _definitions;
        private readonly IReadOnlyDictionary<GameState, StateDefinition> _definitionsByState;
        private readonly IWindowManager _windowManager;
        private readonly IWindowTarget _windowTarget;
        private readonly IScreenCapture _capture;
        private readonly ITemplateMatcher _matcher;
        private readonly ILogService _logService;

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private int _currentState;
        private string? _currentDetail;
        private bool _disposed;

        public GameStateMachine(
            IEnumerable<StateDefinition> definitions,
            IWindowManager windowManager,
            IWindowTarget windowTarget,
            IScreenCapture capture,
            ITemplateMatcher matcher,
            ILogService logService)
        {
            _definitions = definitions.ToArray();
            if (_definitions.Count == 0)
                throw new ArgumentException("至少需要一个状态定义", nameof(definitions));
            if (_definitions.Select(d => d.State).Distinct().Count() != _definitions.Count)
                throw new ArgumentException("状态定义不能重复", nameof(definitions));

            _definitionsByState = _definitions.ToDictionary(d => d.State);
            _windowManager = windowManager;
            _windowTarget = windowTarget;
            _capture = capture;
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

                    IntPtr hwnd = _windowTarget.Current;
                    if (hwnd == IntPtr.Zero
                        || _windowManager.IsWindowMinimized(hwnd)
                        || !_windowManager.IsForeground(hwnd))
                    {
                        // 没看清画面时不产生新结论，也不推进到期点；回到前台立即补一轮
                        await Task.Delay(ShortLineIntervalMs, token).ConfigureAwait(false);
                        continue;
                    }

                    using Mat frame = _capture.Capture(hwnd);
                    if (frame.Empty())
                    {
                        await Task.Delay(ShortLineIntervalMs, token).ConfigureAwait(false);
                        continue;
                    }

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
            StateTemplate? bestTemplate = null;
            double bestConfidence = double.MinValue;

            foreach (StateDefinition definition in _definitions)
            {
                foreach (StateTemplate template in definition.LongLine)
                {
                    MatchResult match = Find(frame, template);
                    if (!match.IsFound || match.Confidence <= bestConfidence) continue;

                    bestDefinition = definition;
                    bestTemplate = template;
                    bestConfidence = match.Confidence;
                }
            }

            GameState resolved = bestDefinition?.State ?? GameState.Unknown;
            PublishState(resolved, bestTemplate?.Id);
        }

        /// <summary>短线只评估当前状态；它只更新细节，不反向修改长线状态。</summary>
        private void RunShortLine(Mat frame, GameState state)
        {
            StateDefinition definition = _definitionsByState[state];
            StateTemplate? bestTemplate = null;
            double bestConfidence = double.MinValue;

            foreach (StateTemplate template in definition.ShortLine)
            {
                MatchResult match = Find(frame, template);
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

        private MatchResult Find(Mat frame, StateTemplate template)
        {
            if (template.Roi == null)
                return _matcher.Find(frame, template.Image, template.Threshold);

            RectangleF roi = template.Roi.Value;
            int x = Math.Clamp((int)(frame.Width * roi.X), 0, frame.Width);
            int y = Math.Clamp((int)(frame.Height * roi.Y), 0, frame.Height);
            int width = Math.Clamp((int)(frame.Width * roi.Width), 0, frame.Width - x);
            int height = Math.Clamp((int)(frame.Height * roi.Height), 0, frame.Height - y);
            if (width <= 0 || height <= 0)
                return new MatchResult { IsFound = false };

            using var sub = new Mat(frame, new Rect(x, y, width, height));
            return _matcher.Find(sub, template.Image, template.Threshold);
        }

        public void Dispose()
        {
            Stop();
            if (_disposed) return;
            _disposed = true;

            // 长线与短线允许共享同一个模板对象；每张图只释放一次
            var images = new HashSet<Mat>(ReferenceEqualityComparer.Instance);
            foreach (StateTemplate template in _definitions.SelectMany(d => d.LongLine.Concat(d.ShortLine)))
            {
                if (images.Add(template.Image)) template.Image.Dispose();
            }
        }
    }
}
