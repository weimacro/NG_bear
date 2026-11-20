using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NG_bear.core.Logging;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;

namespace NG_bear.core.Direction
{
    /// <summary>
    /// 方向 HUD 监控循环。
    ///
    /// 输入：游戏前台时的方向 HUD ROI（由 DirectionHudRecognizer 负责）。
    /// 输出：
    ///   - 结构化日志（每次原始观测、每次原始标签变化、每次稳定状态切换、每次失败）；
    ///   - LabelTransitionDetected 事件（稳定状态切换，携带最后一帧旧标签 + 第一帧新标签 +
    ///     两帧之间全部原始标签变化）；
    ///   - RawLabel / CurrentLabel 查询接口（原始状态与防抖状态分离）。
    ///
    /// 三种状态必须分清：
    ///   RawLabel        —— 上一帧 OCR 直接读到的标签，不做任何过滤；
    ///   CurrentLabel    —— 连续 N 帧确认后的稳定标签；
    ///   hud_change      —— 只有稳定状态切换才会产生，中间标签通过 raw_path 保留。
    ///
    /// 为什么单独一个循环：坐标识别循环周期 150ms，方向 HUD 不需要那么快；
    /// 独立 200ms 周期可以减少与坐标 OCR 的锁竞争，也方便后续只暂停方向模块。
    ///
    /// 本循环不做绝对方向计算，也不修改地图箭头。
    /// </summary>
    public sealed class DirectionHudMonitor : IDisposable
    {
        private readonly DirectionHudRecognizer _recognizer;
        private readonly IWindowManager _windowManager;
        private readonly ILogService _logService;
        private readonly GameStateMachine _stateMachine;

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private HudLabelStabilizer _stabilizer = new();
        private HudRawLabelTracker _rawTracker = new();
        private HudDirectionObservation? _lastObservation;

        // 观测序号：hud_obs / hud_fail / hud_raw_change 共用，便于从日志还原完整顺序
        private long _observationSeq;

        private bool _paused;
        private bool _manualPaused;
        private int _consecutiveFailures;
        private long _lastFailureLogMs = long.MinValue / 2;

        /// <summary>确认的标签切换事件（供第四轮校准模块订阅）</summary>
        public event Action<HudTransitionEvent>? LabelTransitionDetected;

        public DirectionHudMonitor(
            DirectionHudRecognizer recognizer,
            IWindowManager windowManager,
            ILogService logService,
            GameStateMachine stateMachine)
        {
            _recognizer = recognizer;
            _windowManager = windowManager;
            _logService = logService;
            _stateMachine = stateMachine;
        }

        /// <summary>已确认的稳定标签</summary>
        public CompassLabel CurrentLabel => _stabilizer.CurrentLabel;

        /// <summary>上一帧直接读到的原始标签（未防抖）</summary>
        public CompassLabel RawLabel => _rawTracker.RawLabel;

        public HudDirectionObservation? LastObservation => _lastObservation;

        public void Start()
        {
            if (_cts != null) return;

            // 每次启动都清空稳定器与原始跟踪：跨越登录/暂停后，旧标签不能继续作为连续观测
            _stabilizer = new HudLabelStabilizer();
            _rawTracker = new HudRawLabelTracker();
            _paused = false;
            _manualPaused = false;
            _consecutiveFailures = 0;

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _loopTask = Task.Run(() => LoopAsync(token));
        }

        public void Stop()
        {
            CancellationTokenSource? cts = _cts;
            if (cts == null) return;

            _cts = null;
            Task? task = _loopTask;
            _loopTask = null;

            try { cts.Cancel(); } catch { /* 取消过程中的异常不影响退出 */ }
            try { task?.Wait(1500); } catch { /* 超时/异常都允许，循环会自行结束 */ }

            // 预热阶段（首次加载 OCR 模型）可能超过等待时间：此时后台线程仍在跑，
            // 立刻 Dispose 会让它取 token 时抛 ObjectDisposedException，宁可晚一点释放
            if (task == null || task.IsCompleted)
                cts.Dispose();

            DirectionLog.Detail(_logService, "hud_stop");
        }

        public void Dispose() => Stop();

        private async Task LoopAsync(CancellationToken token)
        {
            // 首次 RecognizeLine 需要加载模型（实测约 1.1 秒）。这里在后台线程先跑一遍，
            // 避免把它算进第一次方向识别的 ocr_ms，也不会阻塞主界面。
            WarmUp(token);

            while (!token.IsCancellationRequested)
            {
                try
                {
                    Poll();
                }
                catch (Exception ex)
                {
                    // 识别链路的任何异常都不能让后台循环退出
                    long now = DirectionClock.NowMs;
                    if (now - _lastFailureLogMs >= 1000)
                    {
                        _lastFailureLogMs = now;
                        DirectionLog.Detail(_logService, "hud_exception",
                            ("type", ex.GetType().Name), ("msg", ex.Message));
                    }
                }

                try
                {
                    await Task.Delay(DirectionSettings.HudOcrIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    // token 源已在 Stop 中释放，正常退出即可
                    break;
                }
            }
        }

        /// <summary>
        /// OCR 预热。失败不致命（真正的识别会再触发一次加载），只记录耗时便于核对。
        /// </summary>
        private void WarmUp(CancellationToken token)
        {
            if (token.IsCancellationRequested) return;

            try
            {
                long warmUpMs = _recognizer.WarmUp();
                DirectionLog.Detail(_logService, "hud_warmup", ("ms", warmUpMs), ("ok", true));
            }
            catch (Exception ex)
            {
                DirectionLog.Detail(_logService, "hud_warmup",
                    ("ok", false), ("type", ex.GetType().Name), ("msg", ex.Message));
            }
        }

        /// <summary>
        /// 布局编辑等需要冻结方向识别时调用：暂停 OCR 但保留后台循环，
        /// 恢复后重新建立原始标签链，避免把暂停前后的两帧当成连续观测。
        /// </summary>
        public void SetManualPaused(bool paused)
        {
            _manualPaused = paused;

            if (paused)
            {
                _rawTracker.Reset();
                DirectionLog.Detail(_logService, "hud_manual_pause");
            }
            else
            {
                DirectionLog.Detail(_logService, "hud_manual_resume");
            }
        }

        private void Poll()
        {
            if (_manualPaused) return;

            // 功能执行前查询能力；状态机不直接启停本循环
            if (!_stateMachine.CanExecute(GameCapability.Direction))
            {
                if (!_paused)
                {
                    _paused = true;
                    _rawTracker.Reset();
                    DirectionLog.Detail(_logService, "hud_pause", ("reason", "state_denied"));
                }
                return;
            }

            // 游戏不在前台时不做 OCR：快速截图路径会截到别的窗口，结果没有意义
            IntPtr hwnd = _windowManager.FindWindow(GameProfile.ProcessName);
            bool available = hwnd != IntPtr.Zero
                             && !_windowManager.IsWindowMinimized(hwnd)
                             && _windowManager.IsForeground(hwnd);

            if (!available)
            {
                if (!_paused)
                {
                    _paused = true;
                    DirectionLog.Detail(_logService, "hud_pause", ("reason", "not_foreground"));
                }
                return;
            }

            if (_paused)
            {
                _paused = false;

                // 暂停期间画面完全不可观测：原始标签链必须断开，不能把暂停前后的两帧当成连续
                _rawTracker.Reset();
                DirectionLog.Detail(_logService, "hud_resume");
            }

            HudDirectionObservation observation = _recognizer.Recognize();
            _lastObservation = observation;
            long seq = ++_observationSeq;

            if (!observation.IsFound)
            {
                _consecutiveFailures++;
                long now = DirectionClock.NowMs;

                // 失败日志节流到 1 秒，避免遮挡/HUD 动画期间刷屏；但计数照常累计给稳定器
                if (now - _lastFailureLogMs >= 1000)
                {
                    _lastFailureLogMs = now;
                    DirectionLog.Detail(_logService, "hud_fail",
                        ("seq", seq),
                        ("reason", observation.FailReason),
                        ("consec", _consecutiveFailures),
                        ("t", observation.CapturedAtMs),
                        ("cap_ms", observation.CaptureMs),
                        ("ocr_ms", observation.OcrMs),
                        ("roi", observation.RoiBounds),
                        ("raw", Quote(observation.RawText)),
                        ("ocr_score", DirectionLog.FormatConfidence(observation.Confidence)));
                }

                HudStabilizerResult failResult = _stabilizer.Push(observation);
                if (failResult.PendingDiscarded != null)
                    LogPendingDiscard(failResult.PendingDiscarded, seq);
                return;
            }

            _consecutiveFailures = 0;

            // 1) 原始观测：每一帧都记录，不做任何过滤
            DirectionLog.Detail(_logService, "hud_obs",
                ("seq", seq),
                ("label", observation.Label.ToChinese()),
                ("ocr_score", DirectionLog.FormatConfidence(observation.Confidence)),
                ("raw", Quote(observation.RawText)),
                ("t", observation.CapturedAtMs),
                ("cap_ms", observation.CaptureMs),
                ("ocr_ms", observation.OcrMs),
                ("roi", observation.RoiBounds),
                ("bbox", observation.LabelBounds));

            // 2) 原始标签变化：与防抖状态无关，先于稳定器推送
            HudRawChangeEvent? rawChange = _rawTracker.Push(
                observation,
                previousWasStable: _stabilizer.CurrentLabel == _rawTracker.RawLabel);

            if (rawChange != null)
                LogRawChange(rawChange, seq);

            // 3) 防抖状态
            HudStabilizerResult result = _stabilizer.Push(observation);

            if (result.PendingDiscarded != null)
                LogPendingDiscard(result.PendingDiscarded, seq);

            if (result.Initialized)
            {
                DirectionLog.Detail(_logService, "hud_init",
                    ("seq", seq),
                    ("label", observation.Label.ToChinese()),
                    ("t", observation.CapturedAtMs));
            }

            if (result.Transition != null)
            {
                HudTransitionEvent transition = EnrichTransition(result.Transition);
                LogTransition(transition, seq);
                LabelTransitionDetected?.Invoke(transition);
            }
        }

        /// <summary>
        /// 把两帧之间的原始变化回填进切换事件，并登记为中间标签。
        /// 这样后续校准既能看到「稳定状态从东变西」，也能看到「中途读到过南」。
        /// </summary>
        private HudTransitionEvent EnrichTransition(HudTransitionEvent transition)
        {
            IReadOnlyList<HudRawChangeEvent> between = _rawTracker.Between(
                transition.Previous.CapturedAtMs,
                transition.FirstNew.CapturedAtMs);

            var intermediate = between
                .Where(c => c.NewLabel != transition.Previous.Label &&
                            c.NewLabel != transition.FirstNew.Label)
                .ToList();

            foreach (HudRawChangeEvent change in intermediate)
                change.IsIntermediate = true;

            transition.RawChangesBetween = between;
            return transition;
        }

        private void LogRawChange(HudRawChangeEvent change, long seq)
        {
            DirectionLog.Detail(_logService, "hud_raw_change",
                ("seq", seq),
                ("raw_seq", change.Sequence),
                ("old", change.PreviousLabel.ToChinese()),
                ("new", change.NewLabel.ToChinese()),
                ("prev_t", change.PreviousObserved.CapturedAtMs),
                ("new_t", change.FirstNew.CapturedAtMs),
                ("gap_ms", change.GapMs),
                ("prev_n", change.PreviousObservationCount),
                ("prev_stable", change.PreviousWasStable),
                ("state", "raw"));
        }

        private void LogPendingDiscard(HudPendingDiscard discard, long seq)
        {
            // 只有一两次观测的标签打上 transient=1，明确它是「短暂观测/待确认」而不是稳定方向
            bool transient = discard.ObservationCount < DirectionSettings.HudLabelConfirmFrames;

            DirectionLog.Detail(_logService, "hud_raw_short",
                ("seq", seq),
                ("label", discard.Label.ToChinese()),
                ("n", discard.ObservationCount),
                ("first_t", discard.FirstCapturedAtMs),
                ("last_t", discard.LastCapturedAtMs),
                ("dur_ms", discard.LastCapturedAtMs - discard.FirstCapturedAtMs),
                ("reason", discard.Reason),
                ("transient", transient),
                ("state", "pending"));
        }

        private void LogTransition(HudTransitionEvent transition, long seq)
        {
            // 原始标签链：东>南>西。raw_mid > 0 表示稳定状态跳过了一个或多个未确认方向，
            // 后续校准不得把它当成一次相邻分界跨越。
            var path = new List<CompassLabel> { transition.Previous.Label };
            foreach (HudRawChangeEvent change in transition.RawChangesBetween)
                path.Add(change.NewLabel);

            if (path[^1] != transition.FirstNew.Label)
                path.Add(transition.FirstNew.Label);

            DirectionLog.Detail(_logService, "hud_change",
                ("seq", seq),
                ("state", "confirmed"),
                ("old", transition.Previous.Label.ToChinese()),
                ("new", transition.FirstNew.Label.ToChinese()),
                ("prev_t", transition.Previous.CapturedAtMs),
                ("new_t", transition.FirstNew.CapturedAtMs),
                ("gap_ms", transition.GapMs),
                ("ocr_fail", transition.OcrFailuresBetween),
                ("raw_path", string.Join(">", path.Select(l => l.ToChinese()))),
                ("raw_mid", transition.RawChangesBetween.Count(c => c.IsIntermediate)),
                ("delta_v", transition.VisualDeltaDegrees),
                ("delta_unc", transition.VisualDeltaDegrees.HasValue
                    ? transition.VisualUncertaintyDegrees
                    : (double?)null));
        }

        private static string Quote(string text)
            => string.IsNullOrEmpty(text) ? "none" : "\"" + text.Replace('"', '\'') + "\"";
    }
}
