using NG_bear.core.Direction;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 相对转角累计：可靠帧正常累加；视觉失败/异常帧绝不能按 0° 处理。
    /// </summary>
    public class RelativeRotationAccumulatorTests
    {
        [Fact]
        public void ReliableDeltas_AreAccumulatedWithUncertainty()
        {
            var accumulator = new RelativeRotationAccumulator();
            accumulator.Reset(0);

            Assert.True(accumulator.Step(66, 1.5, 0.1, isReliable: true).Accepted);
            RotationStepResult second = accumulator.Step(132, 1.5, 0.1, isReliable: true);

            Assert.True(second.Accepted);
            Assert.Equal(3.0, second.AngleDeg, 6);
            Assert.Equal(Math.Sqrt(0.02), second.UncertaintyDeg, 6);
            Assert.True(second.IsContinuous);
        }

        [Fact]
        public void BriefFrameDropWithValidDelta_IsAccepted()
        {
            // 间隔变大但视觉仍然给出了覆盖整段间隔的转角：可以累计
            var accumulator = new RelativeRotationAccumulator();
            accumulator.Reset(0);

            RotationStepResult result = accumulator.Step(160, 2.0, 0.1, isReliable: true);

            Assert.True(result.Accepted);
            Assert.Equal(2.0, result.AngleDeg, 6);
            Assert.True(result.IsContinuous);
        }

        [Fact]
        public void UnreliableFrame_DoesNotFabricateZeroRotation()
        {
            var accumulator = new RelativeRotationAccumulator();
            accumulator.Reset(0);
            accumulator.Step(66, 1.0, 0.1, isReliable: true);
            accumulator.Step(132, 1.0, 0.1, isReliable: true);

            RotationStepResult failed = accumulator.Step(200, 0.0, 0.0, isReliable: false);

            Assert.False(failed.Accepted);
            Assert.True(failed.GapDetected);
            Assert.True(failed.RelocalizeRequired);
            Assert.False(failed.IsContinuous);
            Assert.Equal(2.0, failed.AngleDeg, 6);
            Assert.Equal(180.0, failed.UncertaintyDeg, 6);
        }

        [Fact]
        public void ReliableFrameAfterFailure_DoesNotRestoreContinuity()
        {
            var accumulator = new RelativeRotationAccumulator();
            accumulator.Reset(0);
            accumulator.Step(66, 1.0, 0.1, isReliable: true);
            accumulator.Step(132, 0.0, 0.0, isReliable: false);

            RotationStepResult after = accumulator.Step(198, 1.0, 0.1, isReliable: true);

            Assert.True(after.Accepted);
            Assert.False(after.IsContinuous);
            Assert.Equal(180.0, after.UncertaintyDeg, 6);
            Assert.Equal(2.0, after.AngleDeg, 6);
        }

        [Fact]
        public void OutlierDelta_IsTreatedAsTrackingFailure()
        {
            var accumulator = new RelativeRotationAccumulator(maxFrameDeltaDeg: 30.0);
            accumulator.Reset(0);

            RotationStepResult result = accumulator.Step(66, 45.0, 0.1, isReliable: true);

            Assert.False(result.Accepted);
            Assert.Equal("delta_outlier", result.Reason);
            Assert.Equal(0.0, result.AngleDeg, 6);
        }

        [Fact]
        public void LongFrameGap_RequiresRelocalization()
        {
            var accumulator = new RelativeRotationAccumulator(relocalizeGapMs: 1000);
            accumulator.Reset(0);

            RotationStepResult result = accumulator.Step(2000, 1.0, 0.1, isReliable: true);

            Assert.False(result.Accepted);
            Assert.Equal("frame_gap", result.Reason);
            Assert.True(result.RelocalizeRequired);
        }

        [Fact]
        public void Reset_RestoresContinuityAndClearsUncertainty()
        {
            var accumulator = new RelativeRotationAccumulator();
            accumulator.Reset(0);
            accumulator.Step(66, 0.0, 0.0, isReliable: false);

            accumulator.Reset(100);

            Assert.True(accumulator.IsContinuous);
            Assert.Equal(0.0, accumulator.AngleDeg, 6);
            Assert.Equal(0.0, accumulator.UncertaintyDeg, 6);
        }
    }
}
