using NG_bear.core.Direction.Visual;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// HUD 锚点累计差：同一标签对之间必须比较增量，
    /// 且基准重置后不能把「归零」当成一次巨大转向。
    /// </summary>
    public class HudAnchorAccumulatorTests
    {
        [Fact]
        public void FirstAnchor_HasNoPreviousValue()
        {
            var accumulator = new HudAnchorAccumulator();

            HudAnchorDelta delta = accumulator.Next(0.12);

            Assert.False(delta.HasPrevious);
            Assert.Null(delta.Before);
            Assert.Null(delta.Delta);
            Assert.Equal(0.12, delta.After, 6);
        }

        [Fact]
        public void ConsecutiveAnchors_ReportDeltaBetweenValues()
        {
            var accumulator = new HudAnchorAccumulator();
            accumulator.Next(0.10);

            HudAnchorDelta second = accumulator.Next(0.28);

            Assert.True(second.HasPrevious);
            Assert.Equal(0.10, second.Before!.Value, 6);
            Assert.Equal(0.28, second.After, 6);
            Assert.Equal(0.18, second.Delta!.Value, 6);
        }

        [Fact]
        public void Reset_RemovesPreviousBaseline()
        {
            var accumulator = new HudAnchorAccumulator();
            accumulator.Next(0.10);

            accumulator.Reset();
            HudAnchorDelta afterReset = accumulator.Next(0.0);

            // 重置后再锚点：不能算出 -0.10 这种假转向
            Assert.False(afterReset.HasPrevious);
            Assert.Null(afterReset.Delta);
        }

        [Fact]
        public void NegativeDelta_IsPreservedForOppositeTurns()
        {
            var accumulator = new HudAnchorAccumulator();
            accumulator.Next(0.30);

            HudAnchorDelta delta = accumulator.Next(0.05);

            Assert.Equal(-0.25, delta.Delta!.Value, 6);
        }

        [Fact]
        public void Duration_IsMeasuredBetweenAnchorEvents()
        {
            var accumulator = new HudAnchorAccumulator();
            accumulator.Next(0.10, 1000);

            HudAnchorDelta second = accumulator.Next(0.28, 8000);

            // 不能用两次 OCR 观测的间隔（250ms）当作区间时长
            Assert.Equal(7000, second.DurationMs);
            Assert.Equal(1000, second.BeforeMs);
            Assert.Equal(8000, second.AfterMs);
        }

        [Fact]
        public void FirstAnchor_HasNoDuration()
        {
            var accumulator = new HudAnchorAccumulator();

            HudAnchorDelta first = accumulator.Next(0.10, 5000);

            Assert.Equal(0, first.DurationMs);
            Assert.False(first.HasPrevious);
        }

        [Fact]
        public void Reset_ClearsDurationBaseline()
        {
            var accumulator = new HudAnchorAccumulator();
            accumulator.Next(0.10, 1000);

            accumulator.Reset();
            HudAnchorDelta afterReset = accumulator.Next(0.20, 9000);

            Assert.Equal(0, afterReset.DurationMs);
        }

        [Fact]
        public void FrameCounters_AreSplitByRejectReason()
        {
            var accumulator = new HudAnchorAccumulator();
            accumulator.NoteFrame("ok");
            accumulator.NoteFrame("mixed_motion");
            accumulator.NoteFrame("large_shift");
            accumulator.NoteFrame("high_residual");
            accumulator.NoteFrame("low_inliers");

            HudAnchorDelta delta = accumulator.Next(0.1);

            Assert.Equal(5, delta.Frames);
            Assert.Equal(4, delta.InvalidFrames);
            Assert.Equal(1, delta.ValidFrames);
            Assert.Equal(1, delta.MixedMotionFrames);
            Assert.Equal(1, delta.LargeShiftFrames);
            Assert.Equal(1, delta.HighResidualFrames);
        }

        [Fact]
        public void Counters_AreClearedAfterReadingEachAnchor()
        {
            var accumulator = new HudAnchorAccumulator();
            accumulator.Next(0.1);
            accumulator.NoteFrame("ok");

            accumulator.Next(0.2);
            HudAnchorDelta second = accumulator.Next(0.3);

            Assert.Equal(0, second.Frames);
            Assert.Equal(0, second.InvalidFrames);
        }

        [Fact]
        public void Reset_ClearsCounters()
        {
            var accumulator = new HudAnchorAccumulator();
            accumulator.Next(0.1);
            accumulator.NoteFrame("mixed_motion");

            accumulator.Reset();
            HudAnchorDelta afterReset = accumulator.Next(0.2);

            Assert.Equal(0, afterReset.Frames);
            Assert.Equal(0, afterReset.MixedMotionFrames);
            Assert.False(afterReset.HasPrevious);
        }
    }
}
