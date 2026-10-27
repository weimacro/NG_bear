using System;

namespace NG_bear.core.Direction.Visual
{
    public enum VisualRotationUpdateKind
    {
        /// <summary>第一帧，只建立时间基准</summary>
        Baseline,

        /// <summary>本帧可用，已累计（标定后同时累计角度）</summary>
        Accepted,

        /// <summary>本帧位移不可用（特征/残差/间隔不满足要求）</summary>
        Invalid,

        /// <summary>位移可用，但像素→角度系数未标定：只累计像素，不输出度数</summary>
        Unscaled,

        /// <summary>帧间隔过长或跟踪丢失，累计已清零并要求重新定位</summary>
        Reset
    }

    public readonly record struct VisualRotationUpdate(
        VisualRotationUpdateKind Kind,
        string Reason,
        double DeltaShiftNorm,
        double AccumulatedShiftNorm,
        double? RelativeDeg,
        double UncertaintyDeg,
        bool IsContinuous);

    /// <summary>
    /// 视觉相对转角状态机（纯逻辑，不依赖 OpenCV / 截图）。
    ///
    /// 职责：
    ///   - 处理帧间隔：超过阈值直接清零并要求重新定位，不能跨过不可观测区间继续累计；
    ///   - 把位移交给 VisualMotionGate 判断可用性；
    ///   - 位移可用且已标定时换算成角度并交给 RelativeRotationAccumulator；
    ///   - 位移可用但未标定时只累计像素位移（AccumulatedShiftNorm），并明确标记未标定。
    ///
    /// 未标定时绝不输出 0° 或伪造度数：RelativeDeg 为 null，
    /// 累计器的不确定度被置为完全未知，等待第四轮的 HUD 标定。
    /// </summary>
    public sealed class VisualRotationTracker
    {
        private readonly RelativeRotationAccumulator _accumulator;
        private readonly long _relocalizeGapMs;

        private VisualAngleConverter _converter;
        private double _appliedScale;

        private long _lastFrameMs = -1;
        private bool _hasFrame;
        private int _consecutiveInvalid;

        public VisualRotationTracker(
            VisualAngleConverter? converter = null,
            RelativeRotationAccumulator? accumulator = null,
            long relocalizeGapMs = DirectionSettings.VisualRelocalizeGapMs)
        {
            _converter = converter ?? new VisualAngleConverter();
            _accumulator = accumulator ?? new RelativeRotationAccumulator();
            _relocalizeGapMs = Math.Max(1, relocalizeGapMs);
        }

        /// <summary>从最近一次重置/基准以来的累计像素位移（占处理宽度比例，正=内容向右）</summary>
        public double AccumulatedShiftNorm { get; private set; }

        /// <summary>累计相对转角（度，顺时针为正）。未标定或连续中断时为 null。</summary>
        public double? RelativeDeg => _accumulator.IsContinuous ? _accumulator.AngleDeg : null;

        public double UncertaintyDeg => _accumulator.UncertaintyDeg;

        public bool IsContinuous => _accumulator.IsContinuous;

        public bool IsCalibrated => _converter.IsCalibrated;

        /// <summary>连续不可用帧数：用于日志里区分「偶发丢帧」和「长时间无法跟踪」</summary>
        public int ConsecutiveInvalidFrames => _consecutiveInvalid;

        public VisualRotationUpdate Push(long frameTimeMs, in VisualMotionSample sample)
        {
            if (!_hasFrame)
            {
                _hasFrame = true;
                _lastFrameMs = frameTimeMs;
                _accumulator.Reset(frameTimeMs);
                AccumulatedShiftNorm = 0.0;

                return new VisualRotationUpdate(
                    VisualRotationUpdateKind.Baseline, "baseline", 0.0, 0.0,
                    _converter.IsCalibrated ? 0.0 : (double?)null,
                    _accumulator.UncertaintyDeg, true);
            }

            long gapMs = frameTimeMs - _lastFrameMs;
            _lastFrameMs = frameTimeMs;

            // 间隔过长：中间发生了什么完全未知，之前的累计不能继续沿用
            if (gapMs > _relocalizeGapMs)
            {
                _accumulator.Reset(frameTimeMs);
                AccumulatedShiftNorm = 0.0;
                _consecutiveInvalid = 0;

                return new VisualRotationUpdate(
                    VisualRotationUpdateKind.Reset, "frame_gap", 0.0, 0.0,
                    _converter.IsCalibrated ? 0.0 : (double?)null,
                    0.0, true);
            }

            VisualMotionSample withGap = sample with { GapMs = gapMs };
            VisualMotionDecision decision = VisualMotionGate.Evaluate(withGap);

            if (!decision.IsValid)
            {
                _consecutiveInvalid++;
                _accumulator.Step(frameTimeMs, 0.0, 0.0, isReliable: false);

                return new VisualRotationUpdate(
                    VisualRotationUpdateKind.Invalid, decision.Reason, 0.0,
                    AccumulatedShiftNorm, null, _accumulator.UncertaintyDeg, false);
            }

            _consecutiveInvalid = 0;
            AccumulatedShiftNorm += withGap.ShiftNorm;

            double? deltaDeg = _converter.ToRelativeDegrees(withGap.ShiftNorm);
            if (!deltaDeg.HasValue)
            {
                // 未标定：位移照常累计给人看，但角度保持未知，不编造度数
                _accumulator.Step(frameTimeMs, 0.0, 0.0, isReliable: false);

                return new VisualRotationUpdate(
                    VisualRotationUpdateKind.Unscaled, "scale_uncalibrated",
                    withGap.ShiftNorm, AccumulatedShiftNorm, null,
                    _accumulator.UncertaintyDeg, false);
            }

            double uncalibratedUncertainty = _converter.ToUncertaintyDegrees(
                DirectionSettings.VisualShiftUncertaintyPx / Math.Max(1, DirectionSettings.VisualProcessWidth));

            RotationStepResult step = _accumulator.Step(
                frameTimeMs, deltaDeg.Value, uncalibratedUncertainty, isReliable: true);

            if (!step.Accepted)
            {
                return new VisualRotationUpdate(
                    VisualRotationUpdateKind.Invalid, step.Reason,
                    withGap.ShiftNorm, AccumulatedShiftNorm, null,
                    _accumulator.UncertaintyDeg, false);
            }

            return new VisualRotationUpdate(
                VisualRotationUpdateKind.Accepted, "ok",
                withGap.ShiftNorm, AccumulatedShiftNorm,
                _accumulator.AngleDeg, _accumulator.UncertaintyDeg, step.IsContinuous);
        }

        /// <summary>显式重置（跨世界传送、重新定位成功、模块重启）</summary>
        public void Reset(long frameTimeMs)
        {
            _hasFrame = false;
            _lastFrameMs = frameTimeMs;
            _consecutiveInvalid = 0;
            AccumulatedShiftNorm = 0.0;
            _accumulator.Reset(frameTimeMs);
        }

        /// <summary>
        /// 重新建立角度基准：连续无效帧之后调用。
        /// 保留像素累计（无效帧本来就没贡献位移），角度从 0 重新起算；
        /// 连续无效计数不清零，供上层判断是否已经「跟踪丢失」。
        /// </summary>
        public void Relocalize(long frameTimeMs)
        {
            if (!_hasFrame) return;
            _accumulator.Reset(frameTimeMs);
        }

        /// <summary>
        /// 应用标定得到的「度 / 每整幅宽度」。
        ///
        /// 尺度变化后旧的累计角不再可比，因此角度基准清零重新起算；
        /// 像素累计（AccumulatedShiftNorm）保留——它本身与尺度无关。
        /// 由标定器在「已标定」时才调用，未标定时不得传入。
        /// </summary>
        public void SetScale(double degreesPerWidthUnit)
        {
            if (!double.IsFinite(degreesPerWidthUnit) || degreesPerWidthUnit <= 0.0) return;
            if (_converter.IsCalibrated &&
                Math.Abs(degreesPerWidthUnit - _appliedScale) < 1e-9)
            {
                return;
            }

            _appliedScale = degreesPerWidthUnit;
            _converter = new VisualAngleConverter(0, degreesPerWidthUnit);
            _accumulator.Reset(_hasFrame ? _lastFrameMs : 0);
        }
    }
}
