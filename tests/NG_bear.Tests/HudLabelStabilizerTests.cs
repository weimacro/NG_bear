using NG_bear.core.Direction;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 标签稳定器：单次误读不能改变方向；切换事件必须保留「第一帧新标签」。
    /// </summary>
    public class HudLabelStabilizerTests
    {
        [Fact]
        public void FirstObservation_InitializesWithoutTransition()
        {
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);

            HudStabilizerResult result = stabilizer.Push(TestData.Obs(CompassLabel.East, 0));

            Assert.True(result.Initialized);
            Assert.Null(result.Transition);
            Assert.Equal(CompassLabel.East, stabilizer.CurrentLabel);
        }

        [Fact]
        public void SingleDifferentLabel_DoesNotChangeCurrentLabel()
        {
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);
            stabilizer.Push(TestData.Obs(CompassLabel.East, 0));

            HudStabilizerResult result = stabilizer.Push(TestData.Obs(CompassLabel.North, 200));

            Assert.Null(result.Transition);
            Assert.Equal(CompassLabel.East, stabilizer.CurrentLabel);
        }

        [Fact]
        public void TwoConsecutiveDifferentLabels_ProducesTransitionWithFirstNewFrame()
        {
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);
            stabilizer.Push(TestData.Obs(CompassLabel.East, 0));
            stabilizer.Push(TestData.Obs(CompassLabel.North, 200));

            HudStabilizerResult result = stabilizer.Push(TestData.Obs(CompassLabel.North, 400));

            Assert.NotNull(result.Transition);
            Assert.Equal(CompassLabel.East, result.Transition!.Previous.Label);
            Assert.Equal(CompassLabel.North, result.Transition.FirstNew.Label);
            Assert.Equal(0, result.Transition.Previous.CapturedAtMs);
            Assert.Equal(200, result.Transition.FirstNew.CapturedAtMs);
            Assert.Equal(200, result.Transition.GapMs);
            Assert.Equal(CompassLabel.North, stabilizer.CurrentLabel);
        }

        [Fact]
        public void ReturnToCurrentLabel_RejectsPendingSwitch()
        {
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);
            stabilizer.Push(TestData.Obs(CompassLabel.East, 0));
            stabilizer.Push(TestData.Obs(CompassLabel.North, 200));

            HudStabilizerResult result = stabilizer.Push(TestData.Obs(CompassLabel.East, 400));

            Assert.True(result.PendingRejected);
            Assert.Null(result.Transition);
            Assert.Equal(CompassLabel.East, stabilizer.CurrentLabel);
        }

        [Fact]
        public void OcrFailures_DoNotChangeLabelAndAreCountedInTransition()
        {
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);
            stabilizer.Push(TestData.Obs(CompassLabel.North, 0));

            stabilizer.Push(TestData.Fail(100));
            stabilizer.Push(TestData.Fail(200));

            stabilizer.Push(TestData.Obs(CompassLabel.East, 300));
            HudStabilizerResult result = stabilizer.Push(TestData.Obs(CompassLabel.East, 500));

            Assert.NotNull(result.Transition);
            Assert.Equal(2, result.Transition!.OcrFailuresBetween);
            Assert.Equal(300, result.Transition.FirstNew.CapturedAtMs);
        }

        [Fact]
        public void ConsecutiveFailures_ClearPendingState()
        {
            var stabilizer = new HudLabelStabilizer(
                requiredConfirmations: 2, pendingTimeoutMs: 1200, failResetCount: 3);
            stabilizer.Push(TestData.Obs(CompassLabel.North, 0));
            stabilizer.Push(TestData.Obs(CompassLabel.South, 100));

            Assert.False(stabilizer.Push(TestData.Fail(200)).PendingRejected);
            Assert.False(stabilizer.Push(TestData.Fail(400)).PendingRejected);

            HudStabilizerResult third = stabilizer.Push(TestData.Fail(600));
            Assert.True(third.PendingRejected);
            Assert.Equal(CompassLabel.North, stabilizer.CurrentLabel);
        }

        [Fact]
        public void PendingTimeout_RequiresFreshConfirmation()
        {
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);
            stabilizer.Push(TestData.Obs(CompassLabel.North, 0));

            stabilizer.Push(TestData.Obs(CompassLabel.East, 2000));
            HudStabilizerResult timedOut = stabilizer.Push(TestData.Obs(CompassLabel.East, 3500));

            Assert.True(timedOut.PendingRejected);
            Assert.Null(timedOut.Transition);
            Assert.Equal(CompassLabel.North, stabilizer.CurrentLabel);

            // 超时后第一次观测成为新的待确认起点，必须再确认一次才算切换
            HudStabilizerResult confirmed = stabilizer.Push(TestData.Obs(CompassLabel.East, 3700));

            Assert.NotNull(confirmed.Transition);
            Assert.Equal(3500, confirmed.Transition!.FirstNew.CapturedAtMs);
        }

        // ===== 以下为第二轮修正新增：中间标签不允许被静默丢弃 =====

        [Fact]
        public void SingleFrameIntermediateLabel_IsReportedAsDiscardedNotDropped()
        {
            // 快速转向：东 → 南（只一帧）→ 西（两帧确认）
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);
            stabilizer.Push(TestData.Obs(CompassLabel.East, 0));

            HudStabilizerResult passSouth = stabilizer.Push(TestData.Obs(CompassLabel.South, 200));
            Assert.Null(passSouth.Transition);
            Assert.Equal(CompassLabel.East, stabilizer.CurrentLabel);

            HudStabilizerResult passWest = stabilizer.Push(TestData.Obs(CompassLabel.West, 400));

            // 南被西取代：必须回传「短暂观测」明细
            Assert.True(passWest.PendingRejected);
            Assert.NotNull(passWest.PendingDiscarded);
            Assert.Equal(CompassLabel.South, passWest.PendingDiscarded!.Label);
            Assert.Equal(1, passWest.PendingDiscarded.ObservationCount);
            Assert.Equal("superseded", passWest.PendingDiscarded.Reason);
            Assert.Equal(200, passWest.PendingDiscarded.FirstCapturedAtMs);
            Assert.Equal(200, passWest.PendingDiscarded.LastCapturedAtMs);

            HudStabilizerResult confirmWest = stabilizer.Push(TestData.Obs(CompassLabel.West, 600));

            Assert.NotNull(confirmWest.Transition);
            Assert.Equal(CompassLabel.East, confirmWest.Transition!.Previous.Label);
            Assert.Equal(CompassLabel.West, confirmWest.Transition.FirstNew.Label);
            Assert.Equal(400, confirmWest.Transition.FirstNew.CapturedAtMs);
        }

        [Fact]
        public void PendingRevertedToCurrent_ReportsReasonReverted()
        {
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);
            stabilizer.Push(TestData.Obs(CompassLabel.East, 0));
            stabilizer.Push(TestData.Obs(CompassLabel.North, 200));

            HudStabilizerResult result = stabilizer.Push(TestData.Obs(CompassLabel.East, 400));

            Assert.NotNull(result.PendingDiscarded);
            Assert.Equal("reverted", result.PendingDiscarded!.Reason);
            Assert.Equal(CompassLabel.North, result.PendingDiscarded.Label);
            Assert.Equal(1, result.PendingDiscarded.ObservationCount);
        }

        [Fact]
        public void ConsecutiveFailures_ReportDiscardReasonOcrFailures()
        {
            var stabilizer = new HudLabelStabilizer(
                requiredConfirmations: 2, pendingTimeoutMs: 1200, failResetCount: 3);
            stabilizer.Push(TestData.Obs(CompassLabel.North, 0));
            stabilizer.Push(TestData.Obs(CompassLabel.South, 100));

            stabilizer.Push(TestData.Fail(200));
            stabilizer.Push(TestData.Fail(400));
            HudStabilizerResult third = stabilizer.Push(TestData.Fail(600));

            Assert.NotNull(third.PendingDiscarded);
            Assert.Equal("ocr_failures", third.PendingDiscarded!.Reason);
            Assert.Equal(CompassLabel.South, third.PendingDiscarded.Label);
            Assert.Equal(1, third.PendingDiscarded.ObservationCount);
        }

        [Fact]
        public void PendingTimeout_ReportsDiscardReasonTimeout()
        {
            var stabilizer = new HudLabelStabilizer(requiredConfirmations: 2, pendingTimeoutMs: 1200);
            stabilizer.Push(TestData.Obs(CompassLabel.North, 0));
            stabilizer.Push(TestData.Obs(CompassLabel.East, 2000));

            HudStabilizerResult timedOut = stabilizer.Push(TestData.Obs(CompassLabel.East, 3500));

            Assert.NotNull(timedOut.PendingDiscarded);
            Assert.Equal("timeout", timedOut.PendingDiscarded!.Reason);
            Assert.Equal(2000, timedOut.PendingDiscarded.FirstCapturedAtMs);
        }
    }
}
