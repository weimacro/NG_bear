using NG_bear.core.Direction.Visual;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 转向分段：日志要能区分左转、右转、静止，并给出每段的累计位移。
    /// 本次重点：平滑 + 滞回 + 连续确认，避免把一段转动切成碎片，也避免单帧尖峰造假段。
    /// </summary>
    public class VisualTurnSegmentTrackerTests
    {
        private static VisualTurnSegmentTracker Tracker()
            => new(enterNorm: 0.0015, stillNorm: 0.0005, emaAlpha: 0.4,
                   confirmFrames: 2, idleTimeoutMs: 500, stillMinReportMs: 400);

        [Fact]
        public void ContinuousLeftTurn_IsClosedOnConfirmedDirectionChange()
        {
            VisualTurnSegmentTracker tracker = Tracker();

            Assert.Null(tracker.Push(0, 0.010, true));    // 内容向右 → 镜头左转
            Assert.Null(tracker.Push(100, 0.012, true));
            Assert.Null(tracker.Push(200, 0.008, true));

            // 反向需要连续两帧确认：第一帧只是候选
            Assert.Null(tracker.Push(300, -0.020, true));

            VisualTurnSegment? closed = tracker.Push(400, -0.030, true);

            Assert.NotNull(closed);
            Assert.Equal(VisualTurnDirection.Left, closed!.Direction);
            Assert.Equal("左", closed.DirectionText);
            // 第一帧只用于确认方向；反向帧不计入「左」段
            Assert.Equal(2, closed.ValidFrames);
            Assert.Equal(0.020, closed.ShiftNormSum, 6);
            Assert.Equal(100, closed.StartMs);
            Assert.Equal(400, closed.EndMs);
            Assert.Equal("direction_change", closed.EndReason);
        }

        [Fact]
        public void SegmentDirection_AlwaysMatchesSumSign()
        {
            // 快甩场景：左转过程中夹入一帧大幅反向位移，不能把 dir 和 sum_norm 弄成相反符号
            VisualTurnSegmentTracker tracker = Tracker();

            tracker.Push(0, 0.010, true);
            tracker.Push(100, 0.012, true);
            tracker.Push(200, 0.011, true);
            tracker.Push(300, -0.060, true);   // 大幅反向帧：不计入左段

            VisualTurnSegment? left = tracker.Flush(400, "stopped");

            Assert.NotNull(left);
            Assert.Equal(VisualTurnDirection.Left, left!.Direction);
            Assert.True(left.ShiftNormSum > 0,
                $"左转段累计位移必须为正，实际 {left.ShiftNormSum}");
        }

        [Fact]
        public void RightTurn_UsesCameraPerspective()
        {
            VisualTurnSegmentTracker tracker = Tracker();

            tracker.Push(0, -0.010, true);   // 内容向左 → 镜头右转（第一帧用于确认）
            tracker.Push(100, -0.012, true);

            VisualTurnSegment? closed = tracker.Flush(200, "stopped");

            Assert.NotNull(closed);
            Assert.Equal(VisualTurnDirection.Right, closed!.Direction);
            Assert.Equal("右", closed.DirectionText);
            Assert.Equal(1, closed.ValidFrames);
        }

        [Fact]
        public void ShortStillRun_IsSuppressed()
        {
            VisualTurnSegmentTracker tracker = Tracker();

            tracker.Push(0, 0.0, true);
            tracker.Push(100, 0.0, true);

            // 静止不足 400ms：不输出（返回 null），转向在确认后另起一段
            Assert.Null(tracker.Push(200, 0.010, true));
            Assert.Null(tracker.Push(300, 0.010, true));
        }

        [Fact]
        public void LongStillRun_IsReported()
        {
            VisualTurnSegmentTracker tracker = Tracker();

            tracker.Push(0, 0.0, true);
            tracker.Push(200, 0.0, true);
            tracker.Push(400, 0.0, true);
            tracker.Push(500, 0.010, true);

            VisualTurnSegment? closed = tracker.Push(600, 0.010, true);

            Assert.NotNull(closed);
            Assert.Equal(VisualTurnDirection.Still, closed!.Direction);
            Assert.Equal("静止", closed.DirectionText);
            Assert.True(closed.DurationMs >= 400);
        }

        [Fact]
        public void InvalidFrames_AreNotCountedAndDoNotFakeStillness()
        {
            VisualTurnSegmentTracker tracker = Tracker();

            tracker.Push(0, 0.010, true);
            tracker.Push(100, 0.010, true);

            // 无效帧：不累计、不结束当前段
            Assert.Null(tracker.Push(200, 0.0, valid: false));
            Assert.Null(tracker.Push(350, 0.0, valid: false));

            Assert.Null(tracker.Push(400, 0.010, true));

            VisualTurnSegment? final = tracker.Flush(500, "stopped");

            Assert.NotNull(final);
            Assert.Equal(2, final!.ValidFrames);
            Assert.Equal(0.020, final.ShiftNormSum, 6);
        }

        [Fact]
        public void IdleGap_ClosesSegmentEvenWhenDirectionUnchanged()
        {
            VisualTurnSegmentTracker tracker = Tracker();

            tracker.Push(0, 0.010, true);
            tracker.Push(100, 0.010, true);
            VisualTurnSegment? closed = tracker.Push(2000, 0.010, true);

            Assert.NotNull(closed);
            Assert.Equal("idle_gap", closed!.EndReason);
            Assert.Equal(1, closed.ValidFrames);
        }

        [Fact]
        public void AlternatingNoise_DoesNotFragmentIntoManySegments()
        {
            VisualTurnSegmentTracker tracker = Tracker();

            for (int i = 0; i < 6; i++)
            {
                double shift = i % 2 == 0 ? 0.002 : -0.002;
                Assert.Null(tracker.Push(i * 100, shift, true));
            }

            VisualTurnSegment? closed = tracker.Flush(600, "stopped");

            // 只在静止段内抖动：不应产生左/右转段
            Assert.NotNull(closed);
            Assert.Equal(VisualTurnDirection.Still, closed!.Direction);
        }

        [Fact]
        public void SingleFrameSpike_DoesNotCreateTurnSegment()
        {
            VisualTurnSegmentTracker tracker = Tracker();

            tracker.Push(0, 0.0, true);
            tracker.Push(100, 0.050, true);   // 单帧尖峰

            for (int i = 2; i < 8; i++)
                Assert.Null(tracker.Push(i * 100, 0.0, true));

            VisualTurnSegment? closed = tracker.Flush(800, "stopped");

            Assert.NotNull(closed);
            Assert.Equal(VisualTurnDirection.Still, closed!.Direction);
        }

        [Fact]
        public void Flush_ReturnsCurrentSegmentOnlyOnce()
        {
            VisualTurnSegmentTracker tracker = Tracker();
            tracker.Push(0, 0.010, true);
            tracker.Push(100, 0.010, true);

            VisualTurnSegment? first = tracker.Flush(200, "paused");
            VisualTurnSegment? second = tracker.Flush(300, "paused");

            Assert.NotNull(first);
            Assert.Null(second);
            Assert.Equal(1, first!.ValidFrames);
        }
    }
}
