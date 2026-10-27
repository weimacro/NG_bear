using NG_bear.core.Direction.Visual;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 1 秒性能窗口：除耗时外，还要按「帧」统计拒绝原因、残差/离散度与最长连续无效帧。
    /// </summary>
    public class VisualPerfWindowTests
    {
        private static VisualMotionResult Motion(
            long flowMs = 10, double shiftNorm = 0.01, double residual = 1.0,
            double spread = 0.5, double left = 0.01, double right = 0.01)
            => new()
            {
                IsValid = true,
                FlowMs = flowMs,
                ShiftNorm = shiftNorm,
                ResidualPx = residual,
                SpreadPx = spread,
                LeftShiftPx = left,
                RightShiftPx = right
            };

        [Fact]
        public void EmptyWindow_ProducesEmptySnapshot()
        {
            var window = new VisualPerfWindow();
            VisualPerfSnapshot snapshot = window.Flush();

            Assert.True(snapshot.IsEmpty);
            Assert.Equal(0, snapshot.Frames);
        }

        [Fact]
        public void AggregatesAveragesPercentilesAndCounts()
        {
            var window = new VisualPerfWindow();
            window.Add(2, Motion(flowMs: 10, shiftNorm: 0.00), true, "ok");
            window.Add(4, Motion(flowMs: 20, shiftNorm: 0.01), true, "ok");
            window.Add(6, Motion(flowMs: 30, shiftNorm: 0.02), false, "high_residual");
            window.Add(8, Motion(flowMs: 40, shiftNorm: 0.03), false, "high_residual");

            VisualPerfSnapshot snapshot = window.Flush();

            Assert.Equal(4, snapshot.Frames);
            Assert.Equal(2, snapshot.ValidFrames);
            Assert.Equal(2, snapshot.InvalidFrames);
            Assert.Equal(5.0, snapshot.AvgCaptureMs, 6);
            Assert.Equal(8.0, snapshot.P95CaptureMs, 6);
            Assert.Equal(25.0, snapshot.AvgFlowMs, 6);
            Assert.Equal(40.0, snapshot.P95FlowMs, 6);
            Assert.Equal(0.015, snapshot.MedianShiftNorm, 6);
        }

        [Fact]
        public void ReasonCounts_ArePerFrameNotPerLogLine()
        {
            var window = new VisualPerfWindow();
            window.Add(5, Motion(), false, "high_residual");
            window.Add(5, Motion(), false, "high_residual");
            window.Add(5, Motion(), false, "few_features");
            window.Add(5, Motion(), true, "ok");

            VisualPerfSnapshot snapshot = window.Flush();

            Assert.Equal(2, snapshot.ReasonCounts["high_residual"]);
            Assert.Equal(1, snapshot.ReasonCounts["few_features"]);
            Assert.Equal(1, snapshot.ReasonCounts["ok"]);
        }

        [Fact]
        public void MaxInvalidRun_IsTrackedInsideWindow()
        {
            var window = new VisualPerfWindow();
            window.Add(5, Motion(), false, "low_inliers");
            window.Add(5, Motion(), false, "low_inliers");
            window.Add(5, Motion(), true, "ok");
            window.Add(5, Motion(), false, "high_residual");

            VisualPerfSnapshot snapshot = window.Flush();

            Assert.Equal(2, snapshot.MaxInvalidRun);
        }

        [Fact]
        public void ResidualAndSpread_AreSplitByValidity()
        {
            var window = new VisualPerfWindow();
            window.Add(5, Motion(residual: 1.0, spread: 0.4), true, "ok");
            window.Add(5, Motion(residual: 3.0, spread: 0.6), true, "ok");
            window.Add(5, Motion(residual: 9.0, spread: 6.0, left: 5.0, right: -5.0), false, "high_residual");

            VisualPerfSnapshot snapshot = window.Flush();

            Assert.Equal(2.0, snapshot.AvgResidualValid, 6);
            Assert.Equal(0.5, snapshot.AvgSpreadValid, 6);
            Assert.Equal(9.0, snapshot.AvgResidualInvalid, 6);
            Assert.Equal(6.0, snapshot.AvgSpreadInvalid, 6);
            Assert.Equal(5.0, snapshot.AvgInvalidLeftShift, 6);
            Assert.Equal(-5.0, snapshot.AvgInvalidRightShift, 6);
        }

        [Fact]
        public void Flush_ResetsWindow()
        {
            var window = new VisualPerfWindow();
            window.Add(5, Motion(), true, "ok");
            window.Flush();

            VisualPerfSnapshot second = window.Flush();

            Assert.True(second.IsEmpty);
            Assert.Empty(second.ReasonCounts);
        }
    }
}
