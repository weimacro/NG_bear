using NG_bear.core.Direction;
using NG_bear.core.Direction.Visual;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 视觉相对转角状态机：
    ///   - 未标定时只累计像素位移，绝不输出度数；
    ///   - 不可用帧不改变累计位移，也不能被当成 0°；
    ///   - 长间隔清零并要求重新定位；
    ///   - 单帧角度异常由累计器拒绝。
    /// </summary>
    public class VisualRotationTrackerTests
    {
        private static VisualMotionSample Sample(
            double shiftNorm = -0.1, int features = 200, int matched = 190, int inliers = 180,
            double residual = 0.8, long gapMs = 0)
            => new(features, matched, inliers, residual, shiftNorm, gapMs);

        [Fact]
        public void FirstFrame_IsBaseline()
        {
            var tracker = new VisualRotationTracker(new VisualAngleConverter(0, 100));

            VisualRotationUpdate update = tracker.Push(1000, Sample());

            Assert.Equal(VisualRotationUpdateKind.Baseline, update.Kind);
            Assert.Equal(0.0, update.AccumulatedShiftNorm, 6);
            Assert.Equal(0.0, update.RelativeDeg!.Value, 6);
        }

        [Fact]
        public void Calibrated_AccumulatesDegrees()
        {
            var tracker = new VisualRotationTracker(new VisualAngleConverter(0, 100));
            tracker.Push(0, Sample());

            VisualRotationUpdate first = tracker.Push(100, Sample(shiftNorm: -0.1));
            VisualRotationUpdate second = tracker.Push(200, Sample(shiftNorm: -0.05));

            Assert.Equal(VisualRotationUpdateKind.Accepted, first.Kind);
            Assert.Equal(10.0, first.RelativeDeg!.Value, 6);
            Assert.Equal(15.0, second.RelativeDeg!.Value, 6);
            Assert.Equal(-0.15, second.AccumulatedShiftNorm, 6);
            Assert.True(second.IsContinuous);
        }

        [Fact]
        public void Uncalibrated_AccumulatesShiftButNoDegrees()
        {
            var tracker = new VisualRotationTracker(new VisualAngleConverter(0, 0));
            tracker.Push(0, Sample());

            VisualRotationUpdate update = tracker.Push(100, Sample(shiftNorm: -0.1));

            Assert.Equal(VisualRotationUpdateKind.Unscaled, update.Kind);
            Assert.Equal("scale_uncalibrated", update.Reason);
            Assert.Equal(-0.1, update.AccumulatedShiftNorm, 6);
            Assert.Null(update.RelativeDeg);
            Assert.Null(tracker.RelativeDeg);
            Assert.False(tracker.IsContinuous);
        }

        [Fact]
        public void InvalidFrame_DoesNotChangeAccumulatedShift()
        {
            var tracker = new VisualRotationTracker(new VisualAngleConverter(0, 100));
            tracker.Push(0, Sample());
            tracker.Push(100, Sample(shiftNorm: -0.1));

            VisualRotationUpdate invalid = tracker.Push(200, Sample(features: 3, inliers: 2));

            Assert.Equal(VisualRotationUpdateKind.Invalid, invalid.Kind);
            Assert.Equal("few_features", invalid.Reason);
            Assert.Equal(-0.1, invalid.AccumulatedShiftNorm, 6);
            Assert.Null(invalid.RelativeDeg);
            Assert.Equal(1, tracker.ConsecutiveInvalidFrames);
        }

        [Fact]
        public void LongGap_ResetsAccumulation()
        {
            var tracker = new VisualRotationTracker(new VisualAngleConverter(0, 100));
            tracker.Push(0, Sample());
            tracker.Push(100, Sample());

            VisualRotationUpdate reset = tracker.Push(
                100 + DirectionSettings.VisualRelocalizeGapMs + 1, Sample());

            Assert.Equal(VisualRotationUpdateKind.Reset, reset.Kind);
            Assert.Equal("frame_gap", reset.Reason);
            Assert.Equal(0.0, tracker.AccumulatedShiftNorm, 6);
            Assert.True(tracker.IsContinuous);
        }

        [Fact]
        public void OutlierDelta_IsRejectedByAccumulator()
        {
            // 每幅宽度 200°：0.3 的位移就是 60°，超过单帧上限 30°
            var tracker = new VisualRotationTracker(new VisualAngleConverter(0, 200));
            tracker.Push(0, Sample());

            VisualRotationUpdate update = tracker.Push(100, Sample(shiftNorm: -0.3));

            Assert.Equal(VisualRotationUpdateKind.Invalid, update.Kind);
            Assert.Equal("delta_outlier", update.Reason);
            Assert.Equal(180.0, update.UncertaintyDeg, 6);
        }

        [Fact]
        public void ExplicitReset_ClearsShiftAndRestoresContinuity()
        {
            var tracker = new VisualRotationTracker(new VisualAngleConverter(0, 0));
            tracker.Push(0, Sample());
            tracker.Push(100, Sample(shiftNorm: -0.2));

            tracker.Reset(200);

            Assert.Equal(0.0, tracker.AccumulatedShiftNorm, 6);
            Assert.True(tracker.IsContinuous);
        }
    }
}
