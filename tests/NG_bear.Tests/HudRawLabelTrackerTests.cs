using NG_bear.core.Direction;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 原始标签跟踪：快速连续转向时，中间标签必须保留原始顺序与采集时间，
    /// 不得因为「没被防抖确认」就从记录里消失。
    /// </summary>
    public class HudRawLabelTrackerTests
    {
        [Fact]
        public void ConsecutiveRawChanges_KeepOrderAndCaptureTimes()
        {
            var tracker = new HudRawLabelTracker();

            Assert.Null(tracker.Push(TestData.Obs(CompassLabel.East, 100), previousWasStable: true));

            HudRawChangeEvent? toSouth = tracker.Push(TestData.Obs(CompassLabel.South, 300), previousWasStable: true);
            HudRawChangeEvent? toWest = tracker.Push(TestData.Obs(CompassLabel.West, 500), previousWasStable: false);

            Assert.NotNull(toSouth);
            Assert.NotNull(toWest);
            Assert.Equal(1, toSouth!.Sequence);
            Assert.Equal(2, toWest!.Sequence);
            Assert.Equal(CompassLabel.East, toSouth.PreviousLabel);
            Assert.Equal(CompassLabel.South, toSouth.NewLabel);
            Assert.Equal(100, toSouth.PreviousObserved.CapturedAtMs);
            Assert.Equal(300, toSouth.FirstNew.CapturedAtMs);
            Assert.Equal(200, toSouth.GapMs);
            Assert.Equal(CompassLabel.West, toWest.NewLabel);
            Assert.Equal(500, toWest.FirstNew.CapturedAtMs);

            Assert.Equal(2, tracker.RecentChanges.Count);
            Assert.Equal(new[] { 1, 2 }, new[] { tracker.RecentChanges[0].Sequence, tracker.RecentChanges[1].Sequence });
        }

        [Fact]
        public void SingleObservationLabel_IsMarkedUnstableButStillRecorded()
        {
            var tracker = new HudRawLabelTracker();
            tracker.Push(TestData.Obs(CompassLabel.East, 100), previousWasStable: true);
            tracker.Push(TestData.Obs(CompassLabel.South, 300), previousWasStable: true);
            tracker.Push(TestData.Obs(CompassLabel.West, 500), previousWasStable: false);

            HudRawChangeEvent south = tracker.RecentChanges[0];

            // 南只被读到一帧：次数为 1、离开时不是稳定状态，但记录必须存在
            Assert.Equal(CompassLabel.South, south.NewLabel);
            Assert.Equal(1, tracker.RecentChanges[1].PreviousObservationCount);
            Assert.False(tracker.RecentChanges[1].PreviousWasStable);
        }

        [Fact]
        public void RepeatedSameLabel_DoesNotProduceChange()
        {
            var tracker = new HudRawLabelTracker();
            tracker.Push(TestData.Obs(CompassLabel.North, 100), previousWasStable: true);

            Assert.Null(tracker.Push(TestData.Obs(CompassLabel.North, 300), previousWasStable: true));

            Assert.Equal(2, tracker.RawRunLength);
            Assert.Empty(tracker.RecentChanges);
        }

        [Fact]
        public void OcrFailure_DoesNotBreakRawChain()
        {
            var tracker = new HudRawLabelTracker();
            tracker.Push(TestData.Obs(CompassLabel.North, 100), previousWasStable: true);

            Assert.Null(tracker.Push(TestData.Fail(200), previousWasStable: true));
            Assert.Equal(CompassLabel.North, tracker.RawLabel);
            Assert.Equal(1, tracker.RawRunLength);

            Assert.Null(tracker.Push(TestData.Obs(CompassLabel.North, 300), previousWasStable: true));
            Assert.Equal(2, tracker.RawRunLength);
        }

        [Fact]
        public void Between_ReturnsOnlyChangesInsideWindow()
        {
            var tracker = new HudRawLabelTracker();
            tracker.Push(TestData.Obs(CompassLabel.East, 100), previousWasStable: true);
            tracker.Push(TestData.Obs(CompassLabel.South, 300), previousWasStable: true);
            tracker.Push(TestData.Obs(CompassLabel.West, 500), previousWasStable: false);
            tracker.Push(TestData.Obs(CompassLabel.North, 900), previousWasStable: false);

            // 确认切换发生在 东(最后一次 100) → 西(第一次 500)：
            // 中间的「东→南」「南→西」都在窗口内，900 那条在窗口外
            var between = tracker.Between(100, 500);

            Assert.Equal(2, between.Count);
            Assert.Equal(CompassLabel.South, between[0].NewLabel);
            Assert.Equal(CompassLabel.West, between[1].NewLabel);
        }

        [Fact]
        public void Reset_ClearsSequenceAndState()
        {
            var tracker = new HudRawLabelTracker();
            tracker.Push(TestData.Obs(CompassLabel.East, 100), previousWasStable: true);
            tracker.Push(TestData.Obs(CompassLabel.West, 300), previousWasStable: true);

            tracker.Reset();

            Assert.Equal(CompassLabel.Unknown, tracker.RawLabel);
            Assert.Null(tracker.LastRawObservation);
            Assert.Empty(tracker.RecentChanges);

            // 重置后重新从第一帧开始，序号复位
            Assert.Null(tracker.Push(TestData.Obs(CompassLabel.North, 500), previousWasStable: false));
            HudRawChangeEvent? change = tracker.Push(TestData.Obs(CompassLabel.South, 700), previousWasStable: false);
            Assert.NotNull(change);
            Assert.Equal(1, change!.Sequence);
        }
    }
}
