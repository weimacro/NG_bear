using System.Collections.Generic;
using NG_bear.core.Direction.Visual;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 测试阶段标记：按一次切到下一阶段，走完一轮回到「未标记」。
    /// 阶段只用于给日志分组，不参与任何方向判定。
    /// </summary>
    public class VisualPhaseMarkerTests
    {
        [Fact]
        public void InitiallyUnmarked()
        {
            var marker = new VisualPhaseMarker();

            Assert.Equal(-1, marker.Index);
            Assert.Equal(VisualPhaseMarker.NoPhase, marker.Label);
        }

        [Fact]
        public void Next_CyclesThroughDefaultPhases()
        {
            var marker = new VisualPhaseMarker();

            Assert.Equal("静止30s", marker.Next());
            Assert.Equal(0, marker.Index);
            Assert.Equal("慢左1", marker.Next());
            Assert.Equal(1, marker.Index);
        }

        [Fact]
        public void Next_AfterLastPhase_ReturnsToUnmarked()
        {
            var marker = new VisualPhaseMarker(new List<string> { "A", "B" });

            Assert.Equal("A", marker.Next());
            Assert.Equal("B", marker.Next());
            Assert.Equal(VisualPhaseMarker.NoPhase, marker.Next());
            Assert.Equal(-1, marker.Index);
        }

        [Fact]
        public void Reset_ClearsPhase()
        {
            var marker = new VisualPhaseMarker();
            marker.Next();
            marker.Next();

            marker.Reset();

            Assert.Equal(-1, marker.Index);
            Assert.Equal(VisualPhaseMarker.NoPhase, marker.Label);
        }

        [Fact]
        public void DefaultPhases_CoverAllPlannedStages()
        {
            var marker = new VisualPhaseMarker();

            Assert.Equal(10, marker.Count);
            Assert.Equal("快甩1", VisualPhaseMarker.DefaultPhases[7]);
            Assert.Equal("资源5min", VisualPhaseMarker.DefaultPhases[9]);
        }
    }
}
