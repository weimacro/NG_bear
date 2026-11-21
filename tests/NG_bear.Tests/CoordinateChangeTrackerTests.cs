using NG_bear.core.Map;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 坐标去重 / 传送判定：决定「要不要推 UI」与「是不是传送」的纯逻辑。
    /// </summary>
    public class CoordinateChangeTrackerTests
    {
        private static CoordinateResult Coordinate(int x, int y, int z,
            string world = "主世界", int worldNumber = 1)
            => new()
            {
                IsFound = true,
                X = x,
                Y = y,
                Z = z,
                WorldName = world,
                WorldNumber = worldNumber,
            };

        [Fact]
        public void FirstRecord_IsAlwaysAChange()
        {
            var tracker = new CoordinateChangeTracker();

            Assert.True(tracker.TryRecord(Coordinate(1, 2, 3), out bool teleport));
            Assert.False(teleport);
            Assert.Null(tracker.Previous);
        }

        [Fact]
        public void IdenticalCoordinate_IsNotAChange()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(1, 2, 3), out _);

            Assert.False(tracker.TryRecord(Coordinate(1, 2, 3), out _));
        }

        [Fact]
        public void WorldNumberChange_CountsAsChange()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(1, 2, 3, worldNumber: 1), out _);

            Assert.True(tracker.TryRecord(Coordinate(1, 2, 3, worldNumber: 2), out _));
        }

        [Fact]
        public void LargeJump_IsTeleport()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(0, 0, 0), out _);

            Assert.True(tracker.TryRecord(Coordinate(100, 0, 0), out bool teleport));
            Assert.True(teleport);
            Assert.Equal(0, tracker.Previous!.X);
        }

        [Fact]
        public void SmallMove_IsNotTeleport()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(0, 0, 0), out _);

            Assert.True(tracker.TryRecord(Coordinate(10, 0, 0), out bool teleport));
            Assert.False(teleport);
        }

        [Fact]
        public void DifferentWorld_IsNotTeleport()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(0, 0, 0, world: "主世界"), out _);

            Assert.True(tracker.TryRecord(Coordinate(9000, 0, 0, world: "天空之城"), out bool teleport));
            Assert.False(teleport);
        }

        [Fact]
        public void Reset_AllowsFirstFrameAgain()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(1, 2, 3), out _);
            tracker.Reset();

            Assert.True(tracker.TryRecord(Coordinate(1, 2, 3), out _));
            Assert.Null(tracker.Previous);
        }
    }
}
