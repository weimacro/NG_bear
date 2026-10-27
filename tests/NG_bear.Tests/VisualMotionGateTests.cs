using NG_bear.core.Direction;
using NG_bear.core.Direction.Visual;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 视觉位移可用性判定：不合格的数据必须被拒绝，而不是当成 0° 继续累计。
    /// </summary>
    public class VisualMotionGateTests
    {
        private static VisualMotionSample Sample(
            int features = 200, int matched = 190, int inliers = 180,
            double residual = 0.8, double shiftNorm = 0.01, long gapMs = 100)
            => new(features, matched, inliers, residual, shiftNorm, gapMs);

        [Fact]
        public void NormalSample_IsValid()
        {
            VisualMotionDecision decision = VisualMotionGate.Evaluate(Sample());

            Assert.True(decision.IsValid);
            Assert.Equal("ok", decision.Reason);
        }

        [Fact]
        public void FrameGap_IsRejectedFirst()
        {
            VisualMotionDecision decision = VisualMotionGate.Evaluate(
                Sample(features: 1, gapMs: DirectionSettings.VisualRelocalizeGapMs + 1));

            // 间隔过长时即使特征也不够，仍优先报 frame_gap（说明不连续）
            Assert.False(decision.IsValid);
            Assert.Equal("frame_gap", decision.Reason);
        }

        [Fact]
        public void FewFeatures_IsRejected()
        {
            VisualMotionDecision decision = VisualMotionGate.Evaluate(
                Sample(features: DirectionSettings.VisualMinFeatures - 1, matched: 10, inliers: 10));

            Assert.False(decision.IsValid);
            Assert.Equal("few_features", decision.Reason);
        }

        [Fact]
        public void LowInlierRatio_IsRejected()
        {
            VisualMotionDecision decision = VisualMotionGate.Evaluate(
                Sample(features: 100, matched: 100, inliers: 30));

            Assert.False(decision.IsValid);
            Assert.Equal("low_inliers", decision.Reason);
        }

        [Fact]
        public void InlierRatio_UsesMatchedCountAsDenominator()
        {
            // 特征多、匹配少：按旧口径（内点/特征）= 45/200 = 0.225 会被拒；
            // 正确口径（内点/匹配）= 45/50 = 0.9，应当通过
            VisualMotionDecision decision = VisualMotionGate.Evaluate(
                Sample(features: 200, matched: 50, inliers: 45));

            Assert.True(decision.IsValid);
            Assert.Equal(0.9, Sample(features: 200, matched: 50, inliers: 45).InlierRatio, 6);
        }

        [Fact]
        public void NoMatchedPoints_IsRejectedWithoutDivideByZero()
        {
            VisualMotionSample sample = Sample(features: 200, matched: 0, inliers: 0);

            Assert.Equal(0.0, sample.InlierRatio, 6);

            VisualMotionDecision decision = VisualMotionGate.Evaluate(sample);
            Assert.False(decision.IsValid);
            Assert.Equal("no_match", decision.Reason);
        }

        [Fact]
        public void NegativeCounts_AreRejected()
        {
            VisualMotionDecision decision = VisualMotionGate.Evaluate(
                Sample(features: 200, matched: -1, inliers: 180));

            Assert.False(decision.IsValid);
            Assert.Equal("invalid_count", decision.Reason);
        }

        [Fact]
        public void InlierRatio_IsClampedToValidRange()
        {
            // 内点数不可能超过匹配数：比例最多 1，不能出现 1.5 这种值
            Assert.Equal(1.0, Sample(matched: 100, inliers: 150).InlierRatio, 6);
        }

        [Fact]
        public void HighResidual_IsRejected()
        {
            VisualMotionDecision decision = VisualMotionGate.Evaluate(
                Sample(residual: DirectionSettings.VisualMaxResidualPx + 0.5));

            Assert.False(decision.IsValid);
            Assert.Equal("high_residual", decision.Reason);
        }

        [Fact]
        public void HighSpread_IsRejectedWhenShiftIsSmall()
        {
            // 位移接近静止时，离散度只能用绝对阈值判断
            var sample = new VisualMotionSample(
                FeatureCount: 200, MatchedCount: 190, InlierCount: 180,
                ResidualPx: 0.3, ShiftNorm: 0.001, GapMs: 100,
                SpreadPx: DirectionSettings.VisualMaxSpreadPx + 0.5);

            VisualMotionDecision decision = VisualMotionGate.Evaluate(sample);

            Assert.False(decision.IsValid);
            Assert.Equal("high_spread", decision.Reason);
        }

        [Fact]
        public void FastTurn_WithProportionalSpread_IsAccepted()
        {
            // 快速转动：位移 20px（480 宽下 0.042），离散度 8px。
            // 视差会让离散度随位移变大，因此上限应按比例放大，不能直接判无效。
            var sample = new VisualMotionSample(
                FeatureCount: 200, MatchedCount: 190, InlierCount: 180,
                ResidualPx: 4.0, ShiftNorm: 0.042, GapMs: 100,
                SpreadPx: 8.0, OppositeRatio: 0.05);

            VisualMotionDecision decision = VisualMotionGate.Evaluate(sample);

            Assert.True(decision.IsValid, decision.Reason);
        }

        [Fact]
        public void MixedMotion_IsRejectedBeforeResidual()
        {
            // 有 40% 的点在往反方向走：这是多股运动，不是视差
            var sample = new VisualMotionSample(
                FeatureCount: 200, MatchedCount: 190, InlierCount: 180,
                ResidualPx: 0.5, ShiftNorm: 0.02, GapMs: 100,
                SpreadPx: 2.0, OppositeRatio: 0.4);

            VisualMotionDecision decision = VisualMotionGate.Evaluate(sample);

            Assert.False(decision.IsValid);
            Assert.Equal("mixed_motion", decision.Reason);
        }

        [Fact]
        public void HugeShift_IsReportedAsLargeShiftNotResidual()
        {
            // 大位移必须先报 large_shift：以前残差检查在前，会把跳变误记成残差异常
            var sample = new VisualMotionSample(
                FeatureCount: 200, MatchedCount: 190, InlierCount: 180,
                ResidualPx: 40.0, ShiftNorm: 0.6, GapMs: 100,
                SpreadPx: 30.0, OppositeRatio: 0.3);

            VisualMotionDecision decision = VisualMotionGate.Evaluate(sample);

            Assert.False(decision.IsValid);
            Assert.Equal("large_shift", decision.Reason);
        }

        [Fact]
        public void LargeShift_IsRejected()
        {
            VisualMotionDecision decision = VisualMotionGate.Evaluate(
                Sample(shiftNorm: DirectionSettings.VisualMaxShiftRatio + 0.01));

            Assert.False(decision.IsValid);
            Assert.Equal("large_shift", decision.Reason);
        }

        [Fact]
        public void NonFiniteShift_IsRejected()
        {
            VisualMotionDecision decision = VisualMotionGate.Evaluate(
                Sample(shiftNorm: double.NaN));

            Assert.False(decision.IsValid);
            Assert.Equal("large_shift", decision.Reason);
        }
    }
}
