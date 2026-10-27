using System;
using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Direction
{
    /// <summary>标定样本被拒绝的原因。拒绝样本绝不参与尺度估计。</summary>
    public enum CalibrationRejectReason
    {
        None,
        NotAdjacentLabels,
        IntermediateLabels,
        MissingShiftBaseline,
        NoVisualFrames,
        TooShort,
        UnsteadyAnchor,
        ShiftTooSmall,
        ShiftTooLarge,
        InconsistentDirection,
        InvalidFrames,
        MixedMotion,
        LargeShift,
        HighResidual
    }

    /// <summary>
    /// 一次 HUD 标签切换区间的观测数据（由视觉模块在锚点事件时收集）。
    /// 只有完整、无异常的区间才允许变成标定样本。
    /// </summary>
    public sealed class CalibrationWindow
    {
        public CompassLabel From { get; init; }
        public CompassLabel To { get; init; }

        /// <summary>区间内是否出现过中间标签（东&gt;北&gt;西）。非 0 时无法确定跨了 90°</summary>
        public int IntermediateLabelChanges { get; init; }

        public double? ShiftBefore { get; init; }
        public double? ShiftAfter { get; init; }

        public int Frames { get; init; }
        public int InvalidFrames { get; init; }
        public int MixedMotionFrames { get; init; }
        public int LargeShiftFrames { get; init; }
        public int HighResidualFrames { get; init; }
        public long ObservedAtMs { get; init; }

        /// <summary>区间时长（两次锚点之间），用于剔除只持续几帧的快速甩动</summary>
        public long DurationMs { get; init; }

        /// <summary>区间起点（上一锚点）时刻镜头是否基本静止</summary>
        public bool SteadyBefore { get; init; }

        /// <summary>区间终点（本次锚点）时刻镜头是否基本静止</summary>
        public bool SteadyAfter { get; init; }
    }

    /// <summary>一个可用于标定的样本：已知转角 90° + 该区间累计的像素位移比例。</summary>
    public sealed class CalibrationSample
    {
        public CompassLabel From { get; init; }
        public CompassLabel To { get; init; }

        /// <summary>累计位移比例（正=内容向右）。顺时针转向时为负。</summary>
        public double ShiftDelta { get; init; }

        /// <summary>该标签切换对应的真实转角（相邻标签固定 90°）</summary>
        public double AngleDeg { get; init; } = 90.0;

        /// <summary>本样本给出的换算系数：度 / 每整幅宽度</summary>
        public double DegreesPerWidthUnit { get; init; }

        public int ValidFrames { get; init; }
        public long ObservedAtMs { get; init; }
    }

    /// <summary>
    /// 一次准入判定的结果。
    /// 拒绝时必须能回答「哪个值没通过哪个阈值」：Condition 是判定项名，
    /// ActualValue / Threshold 是对应数值，供日志直接输出。
    /// </summary>
    public readonly record struct CalibrationAttempt(
        bool Accepted,
        CalibrationRejectReason Reason,
        CalibrationSample? Sample,
        string Condition = "",
        double ActualValue = 0.0,
        double Threshold = 0.0);

    /// <summary>标定结果。未标定时 DegreesPerWidthUnit 只是临时中位数，不得用于角度换算。</summary>
    public sealed class DirectionCalibrationResult
    {
        public bool IsCalibrated { get; init; }
        public double DegreesPerWidthUnit { get; init; }
        public int SampleCount { get; init; }
        public int RejectedCount { get; init; }

        /// <summary>样本间相对离散度（IQR / 中位数）</summary>
        public double RelativeSpread { get; init; }

        /// <summary>尺度不确定度换算到 90° 步长上的角度误差（度）</summary>
        public double UncertaintyDeg { get; init; }

        public string Reason { get; init; } = "";
    }

    /// <summary>
    /// 独立的方向校准器（第四步）。
    ///
    /// 原则：
    ///   1. 只使用「相邻标签切换（真实 90°）」作为角度基准，不使用鼠标位移、不使用坐标差分；
    ///   2. 区间必须完整可观测：无基准重置、无中间标签、无混合运动/大位移/高残差、无无效帧；
    ///   3. 单个样本不作数：需要足够样本且尺度离散度足够小，才宣布「已标定」；
    ///   4. 未标定时不输出可用于换算的系数（IsCalibrated=false），避免被下游误用。
    ///
    /// 本类不计算绝对方向，也不写 ViewAngle；只回答「一度对应多少像素比例」。
    /// </summary>
    public sealed class DirectionCalibrator
    {
        private const int MaxRetainedSamples = 100;

        private readonly HudSectorMap _sectors;
        private readonly int _minSamples;
        private readonly double _maxRelativeSpread;
        private readonly double _minShiftNorm;
        private readonly double _maxShiftNorm;

        private readonly List<CalibrationSample> _samples = new();
        private int _rejected;

        public DirectionCalibrator(
            HudSectorMap? sectors = null,
            int minSamples = DirectionSettings.CalibrationMinSamples,
            double maxRelativeSpread = DirectionSettings.CalibrationMaxRelativeSpread,
            double minShiftNorm = DirectionSettings.CalibrationMinShiftNorm,
            double maxShiftNorm = DirectionSettings.CalibrationMaxShiftNorm)
        {
            _sectors = sectors ?? new HudSectorMap();
            _minSamples = Math.Max(1, minSamples);
            _maxRelativeSpread = Math.Max(0.0, maxRelativeSpread);
            _minShiftNorm = Math.Max(0.0, minShiftNorm);
            _maxShiftNorm = Math.Max(_minShiftNorm, maxShiftNorm);
        }

        public IReadOnlyList<CalibrationSample> Samples => _samples;

        public DirectionCalibrationResult Result { get; private set; } = new()
        {
            Reason = "collecting"
        };

        public CalibrationAttempt TryAdd(CalibrationWindow window)
        {
            CalibrationAttempt attempt = Validate(window);

            if (!attempt.Accepted)
            {
                _rejected++;
                Recalculate();
                return attempt;
            }

            _samples.Add(attempt.Sample!);
            if (_samples.Count > MaxRetainedSamples)
                _samples.RemoveAt(0);

            Recalculate();
            return attempt;
        }

        public void Reset()
        {
            _samples.Clear();
            _rejected = 0;
            Result = new DirectionCalibrationResult { Reason = "collecting" };
        }

        private CalibrationAttempt Validate(CalibrationWindow window)
        {
            if (window == null)
                return Reject(CalibrationRejectReason.MissingShiftBaseline, "window", 0, 1);

            double rotation = AngleMath.ShortestDelta(
                _sectors.CenterOf(window.From), _sectors.CenterOf(window.To));

            // 只接受相邻标签（±90°）：跨 180° 或同标签都无法确定真实转角
            double labelAngle = Math.Abs(rotation);
            if (Math.Abs(labelAngle - 90.0) > 0.001)
                return Reject(CalibrationRejectReason.NotAdjacentLabels, "label_angle_delta", labelAngle, 90.0);

            if (window.IntermediateLabelChanges > 0)
                return Reject(CalibrationRejectReason.IntermediateLabels,
                    "intermediate_labels", window.IntermediateLabelChanges, 0);

            if (!window.ShiftBefore.HasValue || !window.ShiftAfter.HasValue)
                return Reject(CalibrationRejectReason.MissingShiftBaseline, "shift_baseline", 0, 1);

            if (window.Frames <= 0)
                return Reject(CalibrationRejectReason.NoVisualFrames, "frames", window.Frames, 1);

            // 只持续几帧的快速甩动不作为比例标定依据。
            // 注意：这里必须用「两次锚点之间」的时长，而不是两次 OCR 观测之间的间隔。
            if (window.Frames < DirectionSettings.CalibrationMinFrames)
                return Reject(CalibrationRejectReason.TooShort,
                    "frames", window.Frames, DirectionSettings.CalibrationMinFrames);

            if (window.DurationMs < DirectionSettings.CalibrationMinDurationMs)
                return Reject(CalibrationRejectReason.TooShort,
                    "duration_ms", window.DurationMs, DirectionSettings.CalibrationMinDurationMs);

            // 锚点两端必须基本静止：分界确认时刻带 HUD 延迟，
            // 若确认时仍在转动，累计位移与 90° 之间会缺掉一段未计入的转动
            if (!window.SteadyBefore || !window.SteadyAfter)
                return Reject(CalibrationRejectReason.UnsteadyAnchor,
                    window.SteadyBefore ? "steady_after" : "steady_before", 0, 1);

            double delta = window.ShiftAfter.Value - window.ShiftBefore.Value;
            double magnitude = Math.Abs(delta);

            if (magnitude < _minShiftNorm)
                return Reject(CalibrationRejectReason.ShiftTooSmall, "shift_norm", magnitude, _minShiftNorm);
            if (magnitude > _maxShiftNorm)
                return Reject(CalibrationRejectReason.ShiftTooLarge, "shift_norm", magnitude, _maxShiftNorm);

            // 顺时针转（rotation>0）时画面内容向左 → delta 必须为负；反过来同理。
            // 这一条直接拦住「快甩后 dir 与 sum_norm 不一致」的区间。
            double expectedSign = -Math.Sign(rotation);
            if (Math.Sign(delta) != Math.Sign(expectedSign))
                return Reject(CalibrationRejectReason.InconsistentDirection,
                    "shift_sign", Math.Sign(delta), Math.Sign(expectedSign));

            // 混合运动/大位移/高残差：零容忍，这类区间不能用于标定
            if (window.MixedMotionFrames > DirectionSettings.CalibrationMaxMixedMotionFrames)
                return Reject(CalibrationRejectReason.MixedMotion,
                    "mixed_motion_frames", window.MixedMotionFrames,
                    DirectionSettings.CalibrationMaxMixedMotionFrames);
            if (window.LargeShiftFrames > DirectionSettings.CalibrationMaxLargeShiftFrames)
                return Reject(CalibrationRejectReason.LargeShift,
                    "large_shift_frames", window.LargeShiftFrames,
                    DirectionSettings.CalibrationMaxLargeShiftFrames);
            if (window.HighResidualFrames > DirectionSettings.CalibrationMaxResidualFrames)
                return Reject(CalibrationRejectReason.HighResidual,
                    "high_residual_frames", window.HighResidualFrames,
                    DirectionSettings.CalibrationMaxResidualFrames);

            // 其它无效帧（特征不足/内点不足等）允许少量缺失：无效帧不参与累计，
            // 少量缺帧只是让样本略欠积分；比例过高说明这一区间不完整，不能当样本。
            int allowedInvalid = Math.Max(
                1,
                (int)Math.Floor(window.Frames * DirectionSettings.CalibrationMaxInvalidRatio));
            if (window.InvalidFrames > allowedInvalid)
                return Reject(CalibrationRejectReason.InvalidFrames,
                    "invalid_frames", window.InvalidFrames, allowedInvalid);

            var sample = new CalibrationSample
            {
                From = window.From,
                To = window.To,
                ShiftDelta = delta,
                AngleDeg = 90.0,
                DegreesPerWidthUnit = 90.0 / magnitude,
                ValidFrames = window.Frames - window.InvalidFrames,
                ObservedAtMs = window.ObservedAtMs
            };

            return new CalibrationAttempt(true, CalibrationRejectReason.None, sample);
        }

        private static CalibrationAttempt Reject(
            CalibrationRejectReason reason, string condition, double actualValue, double threshold)
            => new(false, reason, null, condition, actualValue, threshold);

        private void Recalculate()
        {
            if (_samples.Count == 0)
            {
                Result = new DirectionCalibrationResult
                {
                    IsCalibrated = false,
                    DegreesPerWidthUnit = 0.0,
                    SampleCount = 0,
                    RejectedCount = _rejected,
                    Reason = "collecting"
                };
                return;
            }

            var values = _samples.Select(s => s.DegreesPerWidthUnit).OrderBy(v => v).ToList();
            double median = Percentile(values, 0.50);
            double iqr = Percentile(values, 0.75) - Percentile(values, 0.25);
            double relativeSpread = median > 0 ? iqr / median : double.PositiveInfinity;

            bool enoughSamples = _samples.Count >= _minSamples;
            bool stable = relativeSpread <= _maxRelativeSpread;
            bool calibrated = enoughSamples && stable;

            Result = new DirectionCalibrationResult
            {
                IsCalibrated = calibrated,
                DegreesPerWidthUnit = median,
                SampleCount = _samples.Count,
                RejectedCount = _rejected,
                RelativeSpread = relativeSpread,
                UncertaintyDeg = double.IsFinite(relativeSpread) ? 90.0 * relativeSpread : 180.0,
                Reason = calibrated ? "ok"
                    : !enoughSamples ? "too_few_samples"
                    : "unstable_scale"
            };
        }

        private static double Percentile(List<double> sorted, double percentile)
        {
            if (sorted.Count == 0) return 0.0;
            int index = (int)Math.Ceiling(percentile * sorted.Count) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
        }
    }
}
