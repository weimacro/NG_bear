using System;

namespace NG_bear.core.Direction
{
    /// <summary>单帧相对转角累计结果</summary>
    public readonly struct RotationStepResult
    {
        public bool Accepted { get; init; }
        public bool GapDetected { get; init; }
        public bool RelocalizeRequired { get; init; }
        public bool IsContinuous { get; init; }
        public double AngleDeg { get; init; }
        public double UncertaintyDeg { get; init; }
        public string Reason { get; init; }
    }

    /// <summary>
    /// 相对转角累计器。
    ///
    /// 职责：把视觉模块输出的「本帧相对上一帧转了多少度」累加成「相对某个基准转了多少度」，
    /// 同时维护累计不确定度与连续性标记。
    ///
    /// 关键限制（对应任务书的丢帧要求）：
    ///   - 视觉不可靠或单帧转角异常时，绝不能按 0° 处理：那等于编造「镜头没动」；
    ///   - 一旦发生这种情况，累计角保留原值但不确定度直接置为 180°（完全未知），
    ///     并且 IsContinuous=false，校准模块必须等到新的绝对基准事件才能再次信任角度；
    ///   - 只有显式 Reset（例如跨世界重置、重新定位成功）才能恢复连续性。
    ///
    /// 本类不决定绝对方向，只提供相对量。
    /// </summary>
    public sealed class RelativeRotationAccumulator
    {
        private readonly double _maxFrameDeltaDeg;
        private readonly long _relocalizeGapMs;

        public double AngleDeg { get; private set; }

        /// <summary>累计不确定度（度）。发生丢帧/跟踪失败后为 180°。</summary>
        public double UncertaintyDeg { get; private set; }

        public long LastFrameMs { get; private set; } = -1;
        public bool HasBaseline { get; private set; }

        /// <summary>累计是否仍然连续可信</summary>
        public bool IsContinuous { get; private set; } = true;

        public RelativeRotationAccumulator(
            double maxFrameDeltaDeg = DirectionSettings.VisualMaxFrameDeltaDeg,
            long relocalizeGapMs = DirectionSettings.VisualRelocalizeGapMs)
        {
            _maxFrameDeltaDeg = Math.Max(0.0, maxFrameDeltaDeg);
            _relocalizeGapMs = Math.Max(1, relocalizeGapMs);
        }

        /// <summary>
        /// 以当前帧为新的相对基准（角度归零或指定基准角）。
        /// 跨世界重置、重新定位成功、新的 HUD 校准事件后调用。
        /// </summary>
        public void Reset(long frameTimeMs, double baselineDeg = 0.0)
        {
            AngleDeg = baselineDeg;
            UncertaintyDeg = 0.0;
            LastFrameMs = frameTimeMs;
            HasBaseline = true;
            IsContinuous = true;
        }

        public RotationStepResult Step(
            long frameTimeMs,
            double deltaDeg,
            double deltaUncertaintyDeg,
            bool isReliable)
        {
            if (!HasBaseline)
            {
                Reset(frameTimeMs);
                return new RotationStepResult
                {
                    Accepted = true,
                    IsContinuous = true,
                    AngleDeg = AngleDeg,
                    UncertaintyDeg = 0.0,
                    Reason = "baseline"
                };
            }

            long gapMs = frameTimeMs - LastFrameMs;
            bool frameGap = gapMs > _relocalizeGapMs;
            bool outlier = double.IsNaN(deltaDeg) || Math.Abs(deltaDeg) > _maxFrameDeltaDeg;

            if (!isReliable || frameGap || outlier)
            {
                LastFrameMs = frameTimeMs;
                IsContinuous = false;

                // 未知转角不可假设为 0：直接置为完全未知，等待重新校准
                UncertaintyDeg = 180.0;

                return new RotationStepResult
                {
                    Accepted = false,
                    GapDetected = true,
                    RelocalizeRequired = true,
                    IsContinuous = false,
                    AngleDeg = AngleDeg,
                    UncertaintyDeg = UncertaintyDeg,
                    Reason = !isReliable ? "unreliable"
                        : frameGap ? "frame_gap"
                        : "delta_outlier"
                };
            }

            AngleDeg += deltaDeg;

            // 误差按方差累加（假设各帧误差相互独立）
            double combined = Math.Sqrt(
                UncertaintyDeg * UncertaintyDeg +
                Math.Max(0.0, deltaUncertaintyDeg) * Math.Max(0.0, deltaUncertaintyDeg));

            UncertaintyDeg = Math.Min(180.0, combined);
            LastFrameMs = frameTimeMs;

            return new RotationStepResult
            {
                Accepted = true,
                IsContinuous = IsContinuous,
                AngleDeg = AngleDeg,
                UncertaintyDeg = UncertaintyDeg,
                Reason = "ok"
            };
        }
    }
}
