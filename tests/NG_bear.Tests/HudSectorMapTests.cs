using NG_bear.core.Direction;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 四方向 HUD 的标签中心映射。
    /// 边界位于 45° 是待实测假设，这里只确认代码实现与该假设一致，
    /// 不代表该假设已在游戏中验证。
    /// </summary>
    public class HudSectorMapTests
    {
        private readonly HudSectorMap _map = new();

        [Fact]
        public void CenterOf_DefaultOffset_UsesCardinalAngles()
        {
            Assert.Equal(0.0, _map.CenterOf(CompassLabel.North), 6);
            Assert.Equal(90.0, _map.CenterOf(CompassLabel.East), 6);
            Assert.Equal(180.0, _map.CenterOf(CompassLabel.South), 6);
            Assert.Equal(270.0, _map.CenterOf(CompassLabel.West), 6);
        }

        [Fact]
        public void CenterOf_UnknownLabel_FallsBackToNorthCenter()
        {
            Assert.Equal(0.0, _map.CenterOf(CompassLabel.Unknown), 6);
        }

        [Fact]
        public void CenterOf_CustomBoundaryOffset_ShiftsAllCenters()
        {
            var shifted = new HudSectorMap(boundaryOffsetDeg: 30.0);

            // 分界线偏移变化后，标签中心整体平移同样的角度
            // 边界在 30/120/210/300，北扇区跨 300..30，中心为 345°
            Assert.Equal(345.0, shifted.CenterOf(CompassLabel.North), 6);
            Assert.Equal(75.0, shifted.CenterOf(CompassLabel.East), 6);
            Assert.Equal(165.0, shifted.CenterOf(CompassLabel.South), 6);
            Assert.Equal(255.0, shifted.CenterOf(CompassLabel.West), 6);
        }
    }
}
