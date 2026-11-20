using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Overlay;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Size = System.Drawing.Size;

namespace NG_bear.core.Direction.Visual
{
    /// <summary>
    /// 视觉相对转角监控循环（第三轮）。
    ///
    /// 输入：游戏客户区整帧截图（每次都是新画面，不复用 PrintWindow 的 100ms 缓存）。
    /// 处理：缩放到处理分辨率 → 灰度 → 按排除区域生成掩码 → 稀疏光流求内容位移。
    /// 输出：结构化日志 + 只读相对旋转快照（CurrentRotation）。没有任何 UI 覆盖层。
    ///
    /// 本模块的边界：
    ///   - 只负责「相对视觉旋转」，对外唯一数据边界是 RelativeViewRotationSnapshot；
    ///   - 不产出绝对朝向，不驱动地图箭头，不依赖任何地图业务；
    ///   - 未标定像素→角度系数时只输出位移，绝不输出伪造度数。
    ///
    /// 资源策略：
    ///   - 灰度帧双缓冲轮换，不需要每帧 Clone；
    ///   - 缩放缓冲与掩码只在尺寸/排除区域变化时重建；
    ///   - 截图返回的 Mat 每帧释放（using），Process 对象只创建一次。
    /// </summary>
    public sealed class VisualRotationMonitor : IDisposable, IRelativeViewRotationProvider
    {
        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _screenCapture;
        private readonly ILogService _logService;
        private readonly OverlayLayoutStore _overlayLayoutStore;
        private readonly GameStateMachine _stateMachine;
        private readonly VisualMotionEstimator _estimator = new();
        private readonly VisualRotationTracker _tracker = new();
        private readonly VisualPerfWindow _perf = new();
        private readonly VisualTurnSegmentTracker _turnTracker = new();
        private readonly HudAnchorAccumulator _anchorAccumulator = new();
        private readonly VisualPhaseMarker _phase = new();
        private readonly DirectionCalibrator _calibrator = new();

        // 标定结果由 HUD 线程写入、光流线程读取。x64 上 double 读写是原子的，
        // 最坏情况是晚一帧生效，不影响正确性。
        private double _pendingScale;
        private double _appliedScale;

        // 对外唯一数据边界：每帧更新一次的不可变快照（本模块只提供相对旋转）。
        // 写入方是光流线程（每帧）和 UI 线程（Start / Stop / 暂停），读取方是 HUD 线程。
        // record struct 赋值不是原子的（十几个字段），跨线程直接读可能读到半新半旧的组合，
        // 因此读写都走同一把锁；锁内只做结构体复制，开销远小于一帧光流计算。
        private readonly object _rotationGate = new();
        private RelativeViewRotationSnapshot _rotation = RelativeViewRotationSnapshot.Empty;
        private int _baselineId;
        private double _lastInlierRatio;

        // 锚点时刻画面是否基本静止（用于标定样本过滤）：由光流线程写、HUD 线程读，
        // bool/double 读取在 x64 上是原子的，最坏情况是晚一帧反映。
        private bool _lastFrameWasValid;
        private double _lastValidShiftNorm;
        private bool _lastAnchorSteady;

        // 测试阶段切换键：F10（原 F9 让给「多开主控台」，避免一次按键触发两件事）
        private const int VkPhaseKey = 0x79;
        private bool _phaseKeyDown;
        private long _phaseStartMs;
        private long _phaseStartFrames;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private CancellationTokenSource? _cts;
        private Task? _loopTask;

        // 双缓冲：一个写当前帧，另一个保存上一帧，避免每帧 Clone
        private readonly Mat?[] _grayBuffers = new Mat?[2];
        private int _grayIndex;
        private bool _hasPreviousFrame;
        private Mat? _resizedBuffer;
        private Mat? _mask;

        private Process? _process;

        private long _frameSeq;

        private bool _paused;

        private Size _clientSize;
        private List<Rectangle> _excluded = new();
        private List<Rectangle> _scaledExcluded = new();
        private long _excludedBuiltAtMs;

        private TimeSpan _lastCpuTime;
        private long _lastPerfLogMs;
        private string _lastInvalidReason = "";
        private long _lastInvalidLogMs = long.MinValue / 2;

        // 绑定的游戏窗口：多开时每个实例各自绑定自己的句柄；
        // 传 IntPtr.Zero 时沿用旧的「按进程名查找第一个窗口」行为
        private readonly IntPtr _fixedHwnd;
        private readonly string _instanceTag;

        public VisualRotationMonitor(
            IWindowManager windowManager,
            IScreenCapture screenCapture,
            ILogService logService,
            OverlayLayoutStore overlayLayoutStore,
            GameStateMachine stateMachine,
            IntPtr gameWindow = default,
            string instanceTag = "")
        {
            _windowManager = windowManager;
            _screenCapture = screenCapture;
            _logService = logService;
            _overlayLayoutStore = overlayLayoutStore;
            _stateMachine = stateMachine;
            _fixedHwnd = gameWindow;
            _instanceTag = instanceTag;
        }

        /// <summary>
        /// 当前相对旋转快照（只读）。这是本模块唯一的对外数据边界：
        /// 原始位移累计与角度分开表达，未标定时角度为 null，不冒充 0°。
        /// </summary>
        public RelativeViewRotationSnapshot CurrentRotation
        {
            get
            {
                lock (_rotationGate) return _rotation;
            }
        }

        public void Start()
        {
            if (_cts != null) return;

            _paused = false;
            _frameSeq = 0;
            _hasPreviousFrame = false;
            _tracker.Reset(0);
            _anchorAccumulator.Reset();
            _phase.Reset();
            _phaseKeyDown = false;
            _phaseStartMs = DirectionClock.NowMs;
            _phaseStartFrames = 0;
            _rotation = RelativeViewRotationSnapshot.Empty;
            _baselineId = 0;
            _lastInlierRatio = 0.0;
            _lastFrameWasValid = false;
            _lastValidShiftNorm = 0.0;
            _lastAnchorSteady = false;
            _appliedScale = 0.0;
            _pendingScale = _calibrator.Result.IsCalibrated
                ? _calibrator.Result.DegreesPerWidthUnit
                : 0.0;
            _process = Process.GetCurrentProcess();

            _lastCpuTime = _process.TotalProcessorTime;
            _lastPerfLogMs = DirectionClock.NowMs;

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _loopTask = Task.Run(() => LoopAsync(token));

            DirectionLog.Detail(_logService, "vis_start",
                ("rev", DirectionSettings.DiagnosticsRevision),
                ("phase", _phase.Label),
                ("hwnd", _fixedHwnd),
                ("tag", _instanceTag),
                ("interval_ms", DirectionSettings.VisualFrameIntervalMs),
                ("proc_width", DirectionSettings.VisualProcessWidth),
                ("calibrated", _tracker.IsCalibrated));
        }

        public void Stop()
        {
            CancellationTokenSource? cts = _cts;
            if (cts == null) return;

            _cts = null;
            Task? task = _loopTask;
            _loopTask = null;

            try { cts.Cancel(); } catch { /* 取消异常不影响退出 */ }
            try { task?.Wait(2000); } catch { /* 超时也允许 */ }

            if (task == null || task.IsCompleted)
                cts.Dispose();

            // 停止前先结束当前转向段，保证最后一段不会丢
            VisualTurnSegment? finalTurn = _turnTracker.Flush(DirectionClock.NowMs, "stopped");
            if (finalTurn != null) LogTurnSegment(finalTurn);

            // 停止后不再有任何可用观测：对外快照必须明确表达「无角度」
            SetRotationSnapshot(DirectionClock.NowMs, ViewRotationTrackingState.Stopped,
                null, 180.0, ViewRotationTrend.Unknown);

            ReleaseFrameBuffers();
            _mask?.Dispose();
            _mask = null;
            _resizedBuffer?.Dispose();
            _resizedBuffer = null;

            _process?.Dispose();
            _process = null;

            DirectionLog.Detail(_logService, "vis_stop");
        }

        public void Dispose() => Stop();

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                long frameStart = DirectionClock.NowMs;
                try
                {
                    Poll();
                }
                catch (Exception ex)
                {
                    DirectionLog.Detail(_logService, "vis_exception",
                        ("type", ex.GetType().Name), ("msg", ex.Message));
                }

                int elapsed = (int)(DirectionClock.NowMs - frameStart);
                int delay = Math.Max(0, DirectionSettings.VisualFrameIntervalMs - elapsed);

                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    break;
                }
            }
        }

        private void Poll()
        {
            PollPhaseKey();

            IntPtr hwnd = _fixedHwnd != IntPtr.Zero
                ? _fixedHwnd
                : _windowManager.FindWindow(GameProfile.ProcessName);
            bool available = hwnd != IntPtr.Zero
                             && !_windowManager.IsWindowMinimized(hwnd)
                             && _windowManager.IsForeground(hwnd);
            bool capabilityAllowed = _stateMachine.CanExecute(GameCapability.OpticalFlow);

            if (!available || !capabilityAllowed)
            {
                if (!_paused)
                {
                    _paused = true;
                    // 暂停期间画面完全不可观测：上一帧作废，恢复后必须重建基准帧
                    _hasPreviousFrame = false;
                    _tracker.Reset(0);
                    _anchorAccumulator.Reset();
                    _baselineId++;
                    _lastAnchorSteady = false;

                    // 正在进行的转向段必须收尾，避免把暂停前后的位移算进同一段
                    VisualTurnSegment? pausedTurn = _turnTracker.Flush(DirectionClock.NowMs, "paused");
                    if (pausedTurn != null) LogTurnSegment(pausedTurn);

                    // 暂停期间画面完全不可观测：对外必须明确表达「无相对角度」
                    SetRotationSnapshot(DirectionClock.NowMs, ViewRotationTrackingState.Paused,
                        null, 180.0, ViewRotationTrend.Unknown);

                    DirectionLog.Detail(_logService, "vis_pause",
                        ("reason", capabilityAllowed ? "not_foreground" : "state_denied"));
                }
                return;
            }

            if (_paused)
            {
                _paused = false;
                _hasPreviousFrame = false;
                _tracker.Reset(0);
                _anchorAccumulator.Reset();
                _baselineId++;
                _lastAnchorSteady = false;
                SetRotationSnapshot(DirectionClock.NowMs, ViewRotationTrackingState.Baseline,
                    null, 180.0, ViewRotationTrend.Unknown);
                DirectionLog.Detail(_logService, "vis_resume");
            }

            Rectangle client = _windowManager.GetClientScreenRect(hwnd);
            if (client.Width <= 0 || client.Height <= 0)
            {
                LogInvalid("client_rect_empty", null, 0, 0);
                return;
            }

            double scale = (double)DirectionSettings.VisualProcessWidth / client.Width;
            int procWidth = Math.Max(32, DirectionSettings.VisualProcessWidth);
            int procHeight = Math.Max(32, (int)Math.Round(client.Height * scale));
            var procSize = new OpenCvSharp.Size(procWidth, procHeight);

            RefreshExcludedRects(client.Size, scale, procSize);

            long captureStart = DirectionClock.NowMs;
            using Mat frame = _screenCapture.CaptureRegion(
                hwnd, new Rectangle(0, 0, client.Width, client.Height));
            long captureMs = DirectionClock.NowMs - captureStart;

            if (frame == null || frame.Empty())
            {
                LogInvalid("capture_empty", null, captureMs, 0);
                return;
            }

            EnsureGrayBuffers(procSize);
            Mat resized = _resizedBuffer!;
            Mat currentGray = _grayBuffers[_grayIndex]!;

            Cv2.Resize(frame, resized, procSize, interpolation: InterpolationFlags.Area);
            Cv2.CvtColor(resized, currentGray, ColorConversionCodes.BGR2GRAY);

            long now = DirectionClock.NowMs;

            // 第一帧（或暂停/尺寸变化后）只建立基准，不参与位移累计
            if (!_hasPreviousFrame)
            {
                _hasPreviousFrame = true;
                _grayIndex = 1 - _grayIndex;
                _frameSeq++;
                _lastInlierRatio = 0.0;
                SetRotationSnapshot(now, ViewRotationTrackingState.Baseline,
                    null, 180.0, ViewRotationTrend.Unknown);

                DirectionLog.Detail(_logService, "vis_baseline",
                    ("seq", _frameSeq), ("t", now), ("cap_ms", captureMs),
                    ("phase", _phase.Label));

                return;
            }

            Mat previousGray = _grayBuffers[1 - _grayIndex]!;
            VisualMotionResult motion = _estimator.Estimate(previousGray, currentGray, _mask!);
            _lastInlierRatio = motion.InlierRatio;

            // 当前帧变成下一帧的「上一帧」：交换缓冲，无需 Clone
            _grayIndex = 1 - _grayIndex;

            // 标定生效：必须在累计本帧之前切换尺度，避免同一帧跨两种尺度
            ApplyPendingScale(now);

            VisualRotationUpdate update = _tracker.Push(now, motion.ToSample(0));
            _frameSeq++;

            bool valid = motion.IsValid && update.Kind is
                VisualRotationUpdateKind.Accepted or
                VisualRotationUpdateKind.Unscaled or
                VisualRotationUpdateKind.Baseline;

            string reason = motion.IsValid ? update.Reason : FirstNonEmpty(motion.Reason, update.Reason);

            // 拒绝原因按帧统计（不是日志行）：便于确认 high_residual 到底占多少。
            // 可用帧一律记为 ok，避免把「未标定」混进拒绝原因里，
            // 否则会出现 valid=10 且 r_scale_uncalibrated=10、却没有 r_ok 的矛盾统计。
            string perfReason = valid
                ? "ok"
                : motion.IsValid
                    ? update.Reason
                    : FirstNonEmpty(motion.Reason, update.Reason);
            _perf.Add(captureMs, motion, valid, perfReason);

            // 区间帧统计：供标定判断该区间是否纯净（混合运动/大位移/高残差必须为 0）
            _anchorAccumulator.NoteFrame(perfReason);

            // 锚点时刻「是否静止」样本：标定要求两端都基本静止，避免 HUD 延迟造成的缺口
            _lastFrameWasValid = valid;
            if (valid) _lastValidShiftNorm = motion.ShiftNorm;

            // 转向分段：只有可用帧参与，无效帧不会伪装成「静止」
            VisualTurnSegment? closedSegment = _turnTracker.Push(now, motion.ShiftNorm, valid);
            if (closedSegment != null) LogTurnSegment(closedSegment);

            if (DirectionSettings.VisualVerboseLog)
            {
                DirectionLog.Detail(_logService, "vis_frame",
                    ("seq", _frameSeq),
                    ("t", now),
                    ("kind", update.Kind.ToString().ToLowerInvariant()),
                    ("reason", reason),
                    ("feat", motion.FeatureCount),
                    ("matched", motion.MatchedCount),
                    ("inlier", motion.InlierCount),
                    ("inlier_ratio", motion.InlierRatio),
                    ("feat_pass", motion.FeaturePass),
                    ("resid", motion.ResidualPx),
                    ("spread", motion.SpreadPx),
                    ("dy", motion.MedianDyPx),
                    ("dx_l", motion.LeftShiftPx),
                    ("dx_r", motion.RightShiftPx),
                    ("dx_norm", motion.ShiftNorm),
                    ("acc_norm", update.AccumulatedShiftNorm),
                    ("deg", update.RelativeDeg),
                    ("deg_unc", update.UncertaintyDeg),
                    ("cap_ms", captureMs),
                    ("flow_ms", motion.FlowMs));
            }

            if (update.Kind == VisualRotationUpdateKind.Reset)
            {
                // 累计位移已清零：锚点基准必须同步清空，否则下一次锚点差值会是一个巨大的负数
                _anchorAccumulator.Reset();
                _baselineId++;
                _lastAnchorSteady = false;

                DirectionLog.Detail(_logService, "vis_reset",
                    ("reason", update.Reason), ("phase", _phase.Label));

                VisualTurnSegment? flushed = _turnTracker.Flush(now, "frame_gap");
                if (flushed != null) LogTurnSegment(flushed);
            }
            else if (!valid)
            {
                LogInvalid(reason, motion, captureMs, motion.FlowMs);

                // 无效帧意味着「自基准以来的角度积分」出现缺口：
                // 立即重建角度基准，后续帧从 0 重新累计；像素累计保留。
                _tracker.Relocalize(now);

                // 连续大量无效帧 = 跟踪中断：对外状态降级，相对角度不再可用
                int lostAt = DirectionSettings.TrackingLostAfterInvalidFrames;
                if (_tracker.ConsecutiveInvalidFrames == lostAt)
                {
                    DirectionLog.Detail(_logService, "vis_degrade",
                        ("phase", _phase.Label),
                        ("invalid_run", _tracker.ConsecutiveInvalidFrames),
                        ("t", now));
                }
            }

            UpdateRotationSnapshot(now, update);

            LogPerfIfDue(now);
        }

        /// <summary>
        /// 每帧刷新对外快照。角度只在「已标定 + 连续」时才有值，
        /// 未标定/跟踪中断一律为 null，绝不拿 0° 冒充有效角度。
        /// </summary>
        private void UpdateRotationSnapshot(long now, in VisualRotationUpdate update)
        {
            ViewRotationTrackingState state;
            if (update.Kind is VisualRotationUpdateKind.Baseline or VisualRotationUpdateKind.Reset)
                state = ViewRotationTrackingState.Baseline;
            else if (_tracker.ConsecutiveInvalidFrames >= DirectionSettings.TrackingLostAfterInvalidFrames)
                state = ViewRotationTrackingState.Degraded;
            else
                state = ViewRotationTrackingState.Tracking;

            // 未标定时 tracker.RelativeDeg 可能因基准重置而等于 0，不能直接对外：
            // 只有标定完成才允许输出角度，否则一律 null。
            double? degrees = _tracker.IsCalibrated ? _tracker.RelativeDeg : null;
            double uncertainty = degrees.HasValue ? _tracker.UncertaintyDeg : 180.0;

            ViewRotationTrend trend = _turnTracker.CurrentDirection switch
            {
                VisualTurnDirection.Left => ViewRotationTrend.Left,
                VisualTurnDirection.Right => ViewRotationTrend.Right,
                VisualTurnDirection.Still => ViewRotationTrend.Still,
                _ => ViewRotationTrend.Unknown
            };

            SetRotationSnapshot(now, state, degrees, uncertainty, trend);
        }

        private void SetRotationSnapshot(
            long now,
            ViewRotationTrackingState state,
            double? degrees,
            double uncertainty,
            ViewRotationTrend trend)
        {
            RelativeViewRotationSnapshot snapshot = new RelativeViewRotationSnapshot(
                Sequence: _frameSeq,
                TimestampMs: now,
                BaselineId: _baselineId,
                AccumulatedShiftNorm: _tracker.AccumulatedShiftNorm,
                RelativeDegrees: degrees,
                UncertaintyDegrees: uncertainty,
                IsCalibrated: _tracker.IsCalibrated,
                IsContinuous: _tracker.IsContinuous,
                ConsecutiveInvalidFrames: _tracker.ConsecutiveInvalidFrames,
                ObservationQuality: _lastInlierRatio,
                Trend: trend,
                TrackingState: state);

            // 完整快照在锁外构造，锁内只做一次引用赋值，读方不会看到中间状态
            lock (_rotationGate) _rotation = snapshot;
        }

        /// <summary>
        /// 输出一段转向/静止记录。日志只描述「这一段位移了多少」，
        /// 未标定时 deg=none，不把位移换算成角度。
        /// </summary>
        private void LogTurnSegment(VisualTurnSegment segment)
        {
            DirectionLog.Detail(_logService, "vis_turn",
                ("phase", _phase.Label),
                ("seg", segment.Id),
                ("dir", segment.DirectionText),
                ("start_t", segment.StartMs),
                ("end_t", segment.EndMs),
                ("dur_ms", segment.DurationMs),
                ("sum_norm", segment.ShiftNormSum),
                ("frames", segment.ValidFrames),
                ("acc_norm", _tracker.AccumulatedShiftNorm),
                ("deg", _tracker.IsCalibrated ? _tracker.RelativeDeg : null),
                ("calibrated", _tracker.IsCalibrated),
                ("end", segment.EndReason));
        }

        /// <summary>
        /// 记录一次已确认的 HUD 标签切换发生时，视觉累计位移是多少。
        ///
        /// 只写诊断日志（vis_hud_anchor / vis_cal_*）：输出相对位移与标定样本，
        /// 不构造绝对朝向、不写地图箭头。
        /// 用途是让「像素位移 → 角度」这件事可以被验证：
        ///   - 若多次「东→南」的 acc_norm 量级一致，说明位移与真实 90° 变化成比例；
        ///   - 若量级随场景/速度剧烈变化，说明当前位移模型还不能用于角度换算。
        /// 第四轮的标定必须建立在这类样本上，而不是靠假设。
        ///
        /// 注意：该方法是跨线程调用（来自方向 HUD 循环），只读取不可变快照与累计值。
        /// </summary>
        public void NoteHudTransition(HudTransitionEvent transition)
        {
            if (transition == null) return;

            // 关键是差值：acc_norm 是自基准以来的累计量，同一标签对之间应该比较增量。
            // 基准重置（暂停/重建基准帧/帧间隔过长）后由 _anchorAccumulator.Reset() 断开，
            // 此时 acc_before=null、anchor_delta_norm=null，不会伪造一次巨大转向。
            long now = DirectionClock.NowMs;
            HudAnchorDelta anchor = _anchorAccumulator.Next(_tracker.AccumulatedShiftNorm, now);

            long calBefore = _calibrator.Result.SampleCount;
            bool readyBefore = _calibrator.Result.IsCalibrated;

            // 1) 标定样本准入（独立校准器，不改变光流本身的门槛）
            bool steadyAfter = _lastFrameWasValid &&
                Math.Abs(_lastValidShiftNorm) <= DirectionSettings.CalibrationMaxAnchorShiftNorm;
            bool steadyBefore = _lastAnchorSteady;

            CalibrationAttempt attempt = _calibrator.TryAdd(
                BuildCalibrationWindow(transition, anchor, now, steadyBefore, steadyAfter));
            DirectionCalibrationResult calibration = _calibrator.Result;
            _lastAnchorSteady = steadyAfter;

            if (attempt.Accepted)
            {
                CalibrationSample sample = attempt.Sample!;
                DirectionLog.Detail(_logService, "vis_cal_sample",
                    ("phase", _phase.Label),
                    ("from", sample.From.ToChinese()),
                    ("to", sample.To.ToChinese()),
                    ("delta", sample.ShiftDelta),
                    ("k", sample.DegreesPerWidthUnit),
                    ("sample_duration_ms", anchor.DurationMs),
                    ("sample_frame_count", anchor.Frames),
                    ("valid_frame_count", anchor.ValidFrames),
                    ("invalid_frame_count", anchor.InvalidFrames),
                    ("cal_n_before", calBefore),
                    ("cal_n_after", calibration.SampleCount),
                    ("ready_before", readyBefore),
                    ("ready_after", calibration.IsCalibrated),
                    ("n", calibration.SampleCount),
                    ("spread", calibration.RelativeSpread),
                    ("ready", calibration.IsCalibrated));
            }
            else
            {
                // 每条拒绝都要能直接看出「哪个值没通过哪个阈值」
                DirectionLog.Detail(_logService, "vis_cal_reject",
                    ("phase", _phase.Label),
                    ("reason", attempt.Reason.ToString().ToLowerInvariant()),
                    ("reject_condition", attempt.Condition),
                    ("actual_gate_value", attempt.ActualValue),
                    ("gate_threshold", attempt.Threshold),
                    ("sample_duration_ms", anchor.DurationMs),
                    ("min_duration_ms", DirectionSettings.CalibrationMinDurationMs),
                    ("sample_frame_count", anchor.Frames),
                    ("min_frames", DirectionSettings.CalibrationMinFrames),
                    ("valid_frame_count", anchor.ValidFrames),
                    ("invalid_frame_count", anchor.InvalidFrames),
                    ("anchor_old_label", transition.Previous.Label.ToChinese()),
                    ("anchor_new_label", transition.FirstNew.Label.ToChinese()),
                    ("anchor_pair_start_t", anchor.BeforeMs),
                    ("anchor_pair_end_t", anchor.AfterMs),
                    ("visual_delta", anchor.Delta),
                    ("mixed_frames", anchor.MixedMotionFrames),
                    ("large_frames", anchor.LargeShiftFrames),
                    ("resid_frames", anchor.HighResidualFrames),
                    ("cal_n_before", calBefore),
                    ("cal_n_after", calibration.SampleCount),
                    ("ready_before", readyBefore),
                    ("ready_after", calibration.IsCalibrated));
            }

            if (calibration.IsCalibrated)
                _pendingScale = calibration.DegreesPerWidthUnit;

            // 2) 锚点诊断日志：只描述「标签切换时累计位移是多少」，
            //    不再据此构造绝对朝向（绝对视角不属于当前阶段的基础能力）。
            DirectionLog.Detail(_logService, "vis_hud_anchor",
                ("phase", _phase.Label),
                ("old", transition.Previous.Label.ToChinese()),
                ("new", transition.FirstNew.Label.ToChinese()),
                ("prev_t", transition.Previous.CapturedAtMs),
                ("new_t", transition.FirstNew.CapturedAtMs),
                ("gap_ms", transition.GapMs),
                ("ocr_fail", transition.OcrFailuresBetween),
                ("acc_before", anchor.Before),
                ("acc_after", anchor.After),
                ("anchor_delta_norm", anchor.Delta),
                ("win_frames", anchor.Frames),
                ("win_invalid", anchor.InvalidFrames),
                ("turn", _turnTracker.CurrentDirection?.ToString().ToLowerInvariant() ?? "none"),
                ("deg", _rotation.RelativeDegrees),
                ("calibrated", _rotation.IsCalibrated));
        }

        private static CalibrationWindow BuildCalibrationWindow(
            HudTransitionEvent transition, in HudAnchorDelta anchor, long now,
            bool steadyBefore, bool steadyAfter)
        {
            int intermediate = 0;
            foreach (HudRawChangeEvent change in transition.RawChangesBetween)
            {
                if (change.IsIntermediate) intermediate++;
            }

            long newCaptured = transition.FirstNew.CapturedAtMs;

            // 区间时长必须取「两次锚点事件之间」的时长（anchor.DurationMs）。
            // 以前用 newCaptured - prevCaptured，那只是同一对标签前后两次 OCR 的间隔（约 250ms），
            // 会把 7 秒的样本误判成 tooshort。
            return new CalibrationWindow
            {
                From = transition.Previous.Label,
                To = transition.FirstNew.Label,
                IntermediateLabelChanges = intermediate,
                ShiftBefore = anchor.Before,
                ShiftAfter = anchor.After,
                Frames = anchor.Frames,
                InvalidFrames = anchor.InvalidFrames,
                MixedMotionFrames = anchor.MixedMotionFrames,
                LargeShiftFrames = anchor.LargeShiftFrames,
                HighResidualFrames = anchor.HighResidualFrames,
                DurationMs = anchor.DurationMs,
                SteadyBefore = steadyBefore,
                SteadyAfter = steadyAfter,
                ObservedAtMs = newCaptured != 0 ? newCaptured : now
            };
        }

        /// <summary>
        /// 应用标定器给出的尺度。角度基准会清零重新起算，像素累计保留。
        /// 尺度变化意味着「相对角度」的参考原点发生变化，因此递增视觉基线标识。
        /// </summary>
        private void ApplyPendingScale(long now)
        {
            double scale = _pendingScale;
            if (scale <= 0.0) return;
            if (_appliedScale > 0.0 && Math.Abs(scale - _appliedScale) < 1e-9) return;

            _tracker.SetScale(scale);
            _appliedScale = scale;

            // 尺度变化前后像素累计不可比，锚点差值必须断开
            _anchorAccumulator.Reset();
            _baselineId++;
            _lastAnchorSteady = false;

            DirectionLog.Detail(_logService, "vis_calib_apply",
                ("phase", _phase.Label),
                ("k", scale),
                ("t", now));
        }

        /// <summary>
        /// F9 轮询：按一次切到下一个测试阶段，日志里所有事件都会带 phase=...
        /// 用全局取键状态而不是注册热键，不需要消息循环，也不改变游戏输入。
        /// </summary>
        private void PollPhaseKey()
        {
            bool down = (GetAsyncKeyState(VkPhaseKey) & 0x8000) != 0;
            if (down && !_phaseKeyDown)
            {
                long now = DirectionClock.NowMs;
                string previous = _phase.Label;
                long previousDuration = _phaseStartMs > 0 ? now - _phaseStartMs : 0;
                long previousFrames = _phaseStartFrames > 0 ? _frameSeq - _phaseStartFrames : 0;

                // 先结束当前转向段（仍带旧阶段标签），保证分段统计不会跨越阶段边界
                VisualTurnSegment? flushedTurn = _turnTracker.Flush(now, "phase_change");
                if (flushedTurn != null) LogTurnSegment(flushedTurn);

                string label = _phase.Next();

                // prev_dur_ms / prev_frames 用来核对「静止 30 秒」这类阶段是否真的覆盖了完整时长
                DirectionLog.Detail(_logService, "vis_phase",
                    ("idx", _phase.Index),
                    ("label", label),
                    ("prev", previous),
                    ("prev_dur_ms", previousDuration),
                    ("prev_frames", previousFrames),
                    ("t", now));

                _phaseStartMs = now;
                _phaseStartFrames = _frameSeq;
            }

            _phaseKeyDown = down;
        }

        /// <summary>
        /// 每 1 秒输出一次汇总：帧数、有效/无效、截图与光流耗时、位移中位数、CPU 与工作集。
        /// 这是第三轮「运行资源消耗」关卡的可核对数据来源。
        /// </summary>
        private void LogPerfIfDue(long now)
        {
            if (now - _lastPerfLogMs < DirectionSettings.VisualPerfLogIntervalMs) return;

            long windowMs = now - _lastPerfLogMs;
            double cpuPercent = SampleCpuTotalPercent(windowMs);
            double workingSetMb = Environment.WorkingSet / (1024.0 * 1024.0);

            _lastPerfLogMs = now;
            VisualPerfSnapshot snapshot = _perf.Flush();

            if (snapshot.IsEmpty) return;

            double validPercent = snapshot.Frames > 0
                ? snapshot.ValidFrames * 100.0 / snapshot.Frames
                : 0.0;

            // 本循环自己的工作量占比：帧数 ×（截图 + 光流）耗时 ÷ 窗口时长，
            // 分母是「单核时间」，所以 100% 表示占满一个逻辑核，与 cpu_total_pct 口径不同。
            double loopCorePercent = windowMs > 0
                ? snapshot.Frames * (snapshot.AvgCaptureMs + snapshot.AvgFlowMs) / windowMs * 100.0
                : 0.0;

            // 相对旋转的对外状态：不构造绝对朝向，避免把「相对量」当成「朝向」
            RelativeViewRotationSnapshot rotation = _rotation;

            var fields = new List<(string Key, object? Value)>
            {
                ("rev", DirectionSettings.DiagnosticsRevision),
                ("phase", _phase.Label),
                ("n", snapshot.Frames),
                ("valid", snapshot.ValidFrames),
                ("invalid", snapshot.InvalidFrames),
                ("valid_pct", validPercent),
                ("max_invalid_run", snapshot.MaxInvalidRun),
                ("cap_avg", snapshot.AvgCaptureMs),
                ("cap_p95", snapshot.P95CaptureMs),
                ("flow_avg", snapshot.AvgFlowMs),
                ("flow_p95", snapshot.P95FlowMs),
                // loop_core_pct：本循环自身工作量占「一个逻辑核」的百分比
                ("loop_core_pct", loopCorePercent),
                ("dx_med", snapshot.MedianShiftNorm),
                // 残差与离散度分开：resid 偏大且 spread 也大 = 场景内有多股运动；
                // resid 大但 spread 小 = 个别点漂移/匹配噪声
                ("resid_valid", snapshot.AvgResidualValid),
                ("spread_valid", snapshot.AvgSpreadValid),
                ("resid_invalid", snapshot.AvgResidualInvalid),
                ("spread_invalid", snapshot.AvgSpreadInvalid),
                // 无效帧左右半画面的位移均值：两侧符号相反说明画面里有非旋转运动
                ("inv_dx_l", snapshot.AvgInvalidLeftShift),
                ("inv_dx_r", snapshot.AvgInvalidRightShift),
                ("acc_norm", _tracker.AccumulatedShiftNorm),
                ("deg", _tracker.IsCalibrated ? _tracker.RelativeDeg : null),
                ("calibrated", _tracker.IsCalibrated),
                // 标定：cal_ready=0 时 cal_k 只是临时中位数，不得用于换算
                ("cal_ready", _calibrator.Result.IsCalibrated),
                ("cal_n", _calibrator.Result.SampleCount),
                ("cal_rej", _calibrator.Result.RejectedCount),
                ("cal_k", _calibrator.Result.DegreesPerWidthUnit),
                ("cal_spread", _calibrator.Result.RelativeSpread),
                // 相对旋转契约：rel_ok 才表示角度可用于消费；未标定时 rel_deg=none
                ("track_state", rotation.TrackingState.ToString().ToLowerInvariant()),
                ("rel_ok", rotation.HasRelativeDegrees),
                ("rel_deg", rotation.RelativeDegrees),
                ("rel_unc", rotation.UncertaintyDegrees),
                ("rel_trend", rotation.Trend.ToString().ToLowerInvariant()),
                ("rel_quality", rotation.ObservationQuality),
                ("baseline", rotation.BaselineId),
                ("invalid_run", _tracker.ConsecutiveInvalidFrames),
                // cpu_total_pct：占「系统全部逻辑处理器总容量」的百分比，
                // 例如 100% 表示本进程用满所有核心，8 核机器上用满 1 核约 12.5%。
                // 它是整个进程的指标，不代表光流循环单独占用；光流自身看 loop_core_pct。
                ("cpu_total_pct", cpuPercent),
                ("ws_mb", workingSetMb),
                // gc_mb：托管堆大小。与 ws_mb 一起看，可区分托管堆增长与原生内存/工作集增长
                ("gc_mb", GC.GetTotalMemory(false) / (1024.0 * 1024.0))
            };

            // 各拒绝原因的真实帧数（r_<reason>）：与 vis_invalid 日志行数不是一回事
            foreach (var pair in snapshot.ReasonCounts)
                fields.Add(("r_" + pair.Key, pair.Value));

            DirectionLog.Detail(_logService, "vis_perf", fields.ToArray());
        }

        /// <summary>
        /// 计算占「全部逻辑处理器总容量」的 CPU 百分比。
        /// 公式：本窗口消耗的 CPU 时间 / 窗口墙钟时间 / 逻辑处理器数 × 100。
        /// 因此单核跑满在 8 核机器上约为 12.5，而不是 100。
        /// </summary>
        private double SampleCpuTotalPercent(long windowMs)
        {
            try
            {
                Process? process = _process;
                if (process == null) return 0.0;

                TimeSpan total = process.TotalProcessorTime;
                double cpuMs = (total - _lastCpuTime).TotalMilliseconds;
                _lastCpuTime = total;

                if (windowMs <= 0) return 0.0;
                return Math.Clamp(cpuMs / windowMs / Environment.ProcessorCount * 100.0, 0.0, 100.0);
            }
            catch
            {
                return 0.0;
            }
        }

        /// <summary>
        /// 无效帧日志（各原因 1 秒节流）。即使有效帧明细日志关闭，
        /// 这里也保留三个计数与内点比例，便于从日志直接判断拒绝是否合理。
        /// </summary>
        private void LogInvalid(string reason, VisualMotionResult? motion, double captureMs, double flowMs)
        {
            long now = DirectionClock.NowMs;
            if (reason == _lastInvalidReason && now - _lastInvalidLogMs < 1000) return;

            _lastInvalidReason = reason;
            _lastInvalidLogMs = now;

            DirectionLog.Detail(_logService, "vis_invalid",
                ("phase", _phase.Label),
                ("reason", reason),
                ("t", now),
                ("feat", motion?.FeatureCount ?? 0),
                ("matched", motion?.MatchedCount ?? 0),
                ("inlier", motion?.InlierCount ?? 0),
                ("inlier_ratio", motion?.InlierRatio ?? 0.0),
                ("resid", motion?.ResidualPx ?? 0.0),
                ("dx_norm", motion?.ShiftNorm ?? 0.0),
                ("cap_ms", captureMs),
                ("flow_ms", flowMs),
                ("invalid_run", _tracker.ConsecutiveInvalidFrames));
        }

        /// <summary>
        /// 掩码区域随窗口尺寸变化，也会随用户拖动悬浮面板变化：
        /// 尺寸变了立即重建，否则最多 1 秒刷新一次。掩码只在需要时重建，避免每帧分配。
        /// </summary>
        private void RefreshExcludedRects(Size clientSize, double scale, OpenCvSharp.Size processSize)
        {
            long now = DirectionClock.NowMs;
            bool sizeChanged = clientSize != _clientSize;

            if (!sizeChanged &&
                _mask != null &&
                now - _excludedBuiltAtMs < DirectionSettings.VisualPerfLogIntervalMs)
            {
                return;
            }

            // 两个悬浮面板的布局比例都来自 OverlayLayoutStore；面板在屏幕上不可见时，
            // 多排除一小块区域只会少几个特征点，不会算错角度，所以这里不做可见性判断
            var panels = new List<OverlayLayout>
            {
                _overlayLayoutStore.Get("LogPanel", OverlayLayout.Default),
                _overlayLayoutStore.Get("MapPanel", OverlayLayout.Default)
            };

            _excluded = VisualMaskBuilder.BuildExcludedRects(clientSize, panels);
            _scaledExcluded = ScaleRects(_excluded, scale);
            _clientSize = clientSize;
            _excludedBuiltAtMs = now;

            if (_mask == null || _mask.Size() != processSize)
            {
                _mask?.Dispose();
                _mask = VisualMotionEstimator.CreateMask(processSize, _scaledExcluded);
            }
            else
            {
                // 尺寸没变：就地重绘掩码，避免重新分配 Mat
                _mask.SetTo(Scalar.All(255));
                foreach (Rectangle rect in _scaledExcluded)
                {
                    var clipped = Rectangle.Intersect(
                        rect, new Rectangle(0, 0, processSize.Width, processSize.Height));
                    if (clipped.Width <= 0 || clipped.Height <= 0) continue;

                    Cv2.Rectangle(_mask,
                        new OpenCvSharp.Rect(clipped.X, clipped.Y, clipped.Width, clipped.Height),
                        Scalar.All(0), -1);
                }
            }
        }

        private void EnsureGrayBuffers(OpenCvSharp.Size size)
        {
            bool recreated = false;

            for (int i = 0; i < _grayBuffers.Length; i++)
            {
                Mat? buffer = _grayBuffers[i];
                if (buffer != null && !buffer.Empty() && buffer.Size() == size)
                    continue;

                buffer?.Dispose();
                _grayBuffers[i] = new Mat(size, MatType.CV_8UC1);
                recreated = true;
            }

            if (_resizedBuffer == null || _resizedBuffer.Empty() ||
                _resizedBuffer.Size() != size)
            {
                _resizedBuffer?.Dispose();
                _resizedBuffer = new Mat(size, MatType.CV_8UC3);
                recreated = true;
            }

            // 缓冲一旦重建，旧帧内容就不存在了：必须重新建立基准帧，
            // 否则会拿全零图像当「上一帧」，算出虚假位移
            if (recreated)
                _hasPreviousFrame = false;
        }

        private static List<Rectangle> ScaleRects(List<Rectangle> rects, double scale)
        {
            var scaled = new List<Rectangle>(rects.Count);
            foreach (Rectangle rect in rects)
            {
                scaled.Add(new Rectangle(
                    (int)Math.Floor(rect.X * scale),
                    (int)Math.Floor(rect.Y * scale),
                    (int)Math.Ceiling(rect.Width * scale),
                    (int)Math.Ceiling(rect.Height * scale)));
            }

            return scaled;
        }

        private void ReleaseFrameBuffers()
        {
            foreach (Mat? buffer in _grayBuffers)
                buffer?.Dispose();

            for (int i = 0; i < _grayBuffers.Length; i++)
                _grayBuffers[i] = null;

            _hasPreviousFrame = false;
        }

        private static string FirstNonEmpty(string first, string second)
            => string.IsNullOrEmpty(first) ? second : first;
    }
}
