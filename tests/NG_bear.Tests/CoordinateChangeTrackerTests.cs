using NG_bear.core.Map;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 坐标去重 / 传送二次确认：决定「要不要推 UI」、「是不是传送」、「单帧跳变是不是误读」。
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
        public void LargeJump_IsHeldUntilSecondFrameConfirms()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(0, 0, 0), out _);

            // 第一帧：可疑跳变，挂起不推 UI
            Assert.False(tracker.TryRecord(Coordinate(100, 0, 0), out bool teleport));
            Assert.False(teleport);
            Assert.True(tracker.HasPendingJump);

            // 第二帧仍在附近：确认为真实传送
            Assert.True(tracker.TryRecord(Coordinate(101, 0, 0), out teleport));
            Assert.True(teleport);
            Assert.False(tracker.HasPendingJump);
            Assert.Equal(0, tracker.Previous!.X);
        }

        [Fact]
        public void SingleJumpThenReturnHome_IsDiscardedAsOcrNoise()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(100, 100, 10), out _);

            // OCR 误读出一帧超远坐标
            Assert.False(tracker.TryRecord(Coordinate(9000, 9000, 10), out _));
            Assert.True(tracker.HasPendingJump);

            // 下一帧回到原位置：误读被丢弃，不产生 UI 推送
            Assert.False(tracker.TryRecord(Coordinate(100, 100, 10), out bool teleport));
            Assert.False(teleport);
            Assert.False(tracker.HasPendingJump);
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
        public void DifferentWorld_IsAcceptedImmediatelyWithoutTeleport()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(0, 0, 0, world: "主世界"), out _);

            Assert.True(tracker.TryRecord(Coordinate(9000, 0, 0, world: "天空之城"), out bool teleport));
            Assert.False(teleport);
            Assert.False(tracker.HasPendingJump);
        }

        [Fact]
        public void Reset_AllowsFirstFrameAgain()
        {
            var tracker = new CoordinateChangeTracker();
            tracker.TryRecord(Coordinate(1, 2, 3), out _);
            tracker.TryRecord(Coordinate(9000, 2, 3), out _);   // 挂起一个可疑跳变
            tracker.Reset();

            Assert.False(tracker.HasPendingJump);
            Assert.True(tracker.TryRecord(Coordinate(1, 2, 3), out _));
            Assert.Null(tracker.Previous);
        }
    }
}
