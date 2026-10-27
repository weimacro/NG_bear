using NG_bear.core.Direction;
using NG_bear.Tests.Offline;
using OpenCvSharp;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 相对旋转对外契约的语义：
    ///   - 原始视觉量与角度是两个字段，不能互相冒充；
    ///   - 未标定 / 跟踪中断时不得输出「看起来有效」的 0°；
    ///   - 绝对朝向契约（ViewHeading）与相对旋转不是一回事。
    /// </summary>
    public class RelativeViewRotationSnapshotTests
    {
        private static RelativeViewRotationSnapshot Snapshot(
            double? degrees,
            bool calibrated,
            bool continuous,
            ViewRotationTrackingState state)
            => new(
                Sequence: 1,
                TimestampMs: 100,
                BaselineId: 0,
                AccumulatedShiftNorm: 0.12,
                RelativeDegrees: degrees,
                UncertaintyDegrees: degrees.HasValue ? 2.0 : 180.0,
                IsCalibrated: calibrated,
                IsContinuous: continuous,
                ConsecutiveInvalidFrames: 0,
                ObservationQuality: 0.8,
                Trend: ViewRotationTrend.Left,
                TrackingState: state);

        [Fact]
        public void Empty_ExposesNoDegreesAndFullUncertainty()
        {
            RelativeViewRotationSnapshot empty = RelativeViewRotationSnapshot.Empty;

            Assert.Null(empty.RelativeDegrees);
            Assert.False(empty.HasRelativeDegrees);
            Assert.Equal(180.0, empty.UncertaintyDegrees, 6);
            Assert.Equal(ViewRotationTrackingState.Stopped, empty.TrackingState);
            Assert.Equal(ViewRotationTrend.Unknown, empty.Trend);
        }

        [Fact]
        public void ShiftNormAlone_IsNotTreatedAsAngle()
        {
            RelativeViewRotationSnapshot snapshot = Snapshot(
                degrees: null, calibrated: false, continuous: false,
                state: ViewRotationTrackingState.Tracking);

            // 原始位移可以输出，但它不是角度
            Assert.Equal(0.12, snapshot.AccumulatedShiftNorm, 6);
            Assert.Null(snapshot.RelativeDegrees);
            Assert.False(snapshot.HasRelativeDegrees);
        }

        [Fact]
        public void UncalibratedDegrees_AreNeverAvailable()
        {
            RelativeViewRotationSnapshot snapshot = Snapshot(
                degrees: 0.0, calibrated: false, continuous: true,
                state: ViewRotationTrackingState.Tracking);

            Assert.False(snapshot.HasRelativeDegrees);
        }

        [Fact]
        public void CalibratedContinuousTracking_IsAvailable()
        {
            RelativeViewRotationSnapshot snapshot = Snapshot(
                degrees: 12.5, calibrated: true, continuous: true,
                state: ViewRotationTrackingState.Tracking);

            Assert.True(snapshot.HasRelativeDegrees);
            Assert.Equal(12.5, snapshot.RelativeDegrees!.Value, 6);
        }

        [Fact]
        public void DegradedTracking_IsNotAvailableEvenIfNumberExists()
        {
            RelativeViewRotationSnapshot snapshot = Snapshot(
                degrees: 12.5, calibrated: true, continuous: true,
                state: ViewRotationTrackingState.Degraded);

            Assert.False(snapshot.HasRelativeDegrees);
        }

        [Fact]
        public void UncalibratedFrameGap_DoesNotExposeZeroDegrees()
        {
            using Mat texture = ImageFactory.Texture();
            using var harness = new OfflineDirectionHarness();

            harness.PushStill(texture, 0);
            harness.PushStill(texture, 100);
            OfflineFrameResult reset = harness.PushStill(texture, 3000);

            Assert.Equal("frame_gap", reset.Reason);
            // 累计已清零，但未标定：角度必须为 null，不能用 0° 冒充
            Assert.Null(harness.RelativeDegrees);
            Assert.False(harness.IsCalibrated);
        }

        [Fact]
        public void ViewHeading_Unavailable_HasNoDegrees()
        {
            ViewHeading heading = ViewHeading.Unavailable;

            Assert.False(heading.IsAvailable);
            Assert.Null(heading.HeadingDegrees);
            Assert.Equal(ViewHeadingSource.None, heading.Source);
        }
    }
}
