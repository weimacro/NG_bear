using NG_bear.core.Direction;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 第四步方向校准器：只有「相邻标签 + 干净光流区间」才能成为样本；
    /// 样本足够且尺度稳定才允许宣布已标定。
    /// </summary>
    public class DirectionCalibratorTests
    {
        private static DirectionCalibrator Calibrator(int minSamples = 3)
            => new(minSamples: minSamples, maxRelativeSpread: 0.25,
                   minShiftNorm: 0.01, maxShiftNorm: 0.6);

        private static CalibrationWindow Window(
            CompassLabel from, CompassLabel to, double delta,
            int intermediate = 0, int invalid = 0, int mixed = 0,
            int large = 0, int residual = 0, bool hasBaseline = true,
            int frames = 30, long durationMs = 1500, bool steady = true)
            => new()
            {
                From = from,
                To = to,
                IntermediateLabelChanges = intermediate,
                ShiftBefore = hasBaseline ? 0.0 : null,
                ShiftAfter = hasBaseline ? delta : null,
                Frames = frames,
                InvalidFrames = invalid,
                MixedMotionFrames = mixed,
                LargeShiftFrames = large,
                HighResidualFrames = residual,
                DurationMs = durationMs,
                SteadyBefore = steady,
                SteadyAfter = steady,
                ObservedAtMs = 1000
            };

        [Fact]
        public void CleanAdjacentTransition_ProducesSample()
        {
            DirectionCalibrator calibrator = Calibrator();

            // 北→东是顺时针：画面内容向左，累计位移必须为负
            CalibrationAttempt attempt = calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18));

            Assert.True(attempt.Accepted);
            Assert.Equal(CalibrationRejectReason.None, attempt.Reason);
            Assert.Equal(90.0 / 0.18, attempt.Sample!.DegreesPerWidthUnit, 6);
            Assert.Equal(1, calibrator.Result.SampleCount);
            Assert.False(calibrator.Result.IsCalibrated);
            Assert.Equal("too_few_samples", calibrator.Result.Reason);
        }

        [Fact]
        public void OppositeLabels_AreRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            CalibrationAttempt attempt = calibrator.TryAdd(
                Window(CompassLabel.North, CompassLabel.South, -0.18));

            Assert.False(attempt.Accepted);
            Assert.Equal(CalibrationRejectReason.NotAdjacentLabels, attempt.Reason);
        }

        [Fact]
        public void IntermediateLabels_AreRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            CalibrationAttempt attempt = calibrator.TryAdd(
                Window(CompassLabel.North, CompassLabel.West, -0.18, intermediate: 1));

            Assert.False(attempt.Accepted);
            Assert.Equal(CalibrationRejectReason.IntermediateLabels, attempt.Reason);
        }

        [Fact]
        public void MissingBaseline_IsRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            CalibrationAttempt attempt = calibrator.TryAdd(
                Window(CompassLabel.North, CompassLabel.East, -0.18, hasBaseline: false));

            Assert.False(attempt.Accepted);
            Assert.Equal(CalibrationRejectReason.MissingShiftBaseline, attempt.Reason);
        }

        [Fact]
        public void ShiftTooSmallOrTooLarge_AreRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            Assert.Equal(CalibrationRejectReason.ShiftTooSmall,
                calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.005)).Reason);
            Assert.Equal(CalibrationRejectReason.ShiftTooLarge,
                calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.70)).Reason);
            Assert.Equal(0, calibrator.Result.SampleCount);
        }

        [Fact]
        public void WrongDirectionSign_IsRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            // 北→东是顺时针，位移却为正：说明这一段不可信（快甩时最容易出现）
            CalibrationAttempt attempt = calibrator.TryAdd(
                Window(CompassLabel.North, CompassLabel.East, 0.18));

            Assert.False(attempt.Accepted);
            Assert.Equal(CalibrationRejectReason.InconsistentDirection, attempt.Reason);
        }

        [Fact]
        public void DirtyWindows_AreRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            // 30 帧允许 3 帧普通无效；超过则说明区间不完整
            Assert.Equal(CalibrationRejectReason.InvalidFrames,
                calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18, invalid: 5)).Reason);
            Assert.Equal(CalibrationRejectReason.MixedMotion,
                calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18, mixed: 1)).Reason);
            Assert.Equal(CalibrationRejectReason.LargeShift,
                calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18, large: 1)).Reason);
            Assert.Equal(CalibrationRejectReason.HighResidual,
                calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18, residual: 1)).Reason);

            Assert.Equal(0, calibrator.Result.SampleCount);
            Assert.Equal(4, calibrator.Result.RejectedCount);
        }

        [Fact]
        public void FewOrdinaryInvalidFrames_AreTolerated()
        {
            DirectionCalibrator calibrator = Calibrator();

            // 30 帧里 2 帧特征不足：仍可作为样本（这些帧本来就没计入累计位移）
            CalibrationAttempt attempt = calibrator.TryAdd(
                Window(CompassLabel.North, CompassLabel.East, -0.18, invalid: 2));

            Assert.True(attempt.Accepted);
        }

        [Fact]
        public void WindowWithoutVisualFrames_IsRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            CalibrationAttempt attempt = calibrator.TryAdd(new CalibrationWindow
            {
                From = CompassLabel.North,
                To = CompassLabel.East,
                ShiftBefore = 0.0,
                ShiftAfter = -0.18,
                Frames = 0,
                ObservedAtMs = 1000
            });

            Assert.False(attempt.Accepted);
            Assert.Equal(CalibrationRejectReason.NoVisualFrames, attempt.Reason);
        }

        [Fact]
        public void TooShortWindow_IsRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            // 只有 6 帧、300ms 的快速甩动：不能作为比例标定依据
            CalibrationAttempt attempt = calibrator.TryAdd(
                Window(CompassLabel.North, CompassLabel.East, -0.18, frames: 6, durationMs: 300));

            Assert.False(attempt.Accepted);
            Assert.Equal(CalibrationRejectReason.TooShort, attempt.Reason);
        }

        [Fact]
        public void UnsteadyAnchor_IsRejected()
        {
            DirectionCalibrator calibrator = Calibrator();

            // 锚点确认时镜头仍在转：累计位移与 90° 之间缺了一段未计入的转动
            CalibrationAttempt attempt = calibrator.TryAdd(
                Window(CompassLabel.North, CompassLabel.East, -0.18, steady: false));

            Assert.False(attempt.Accepted);
            Assert.Equal(CalibrationRejectReason.UnsteadyAnchor, attempt.Reason);
        }

        [Fact]
        public void RejectedSample_DoesNotChangeScale()
        {
            DirectionCalibrator calibrator = Calibrator();

            calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18));
            calibrator.TryAdd(Window(CompassLabel.East, CompassLabel.South, -0.18));
            double before = calibrator.Result.DegreesPerWidthUnit;
            int countBefore = calibrator.Result.SampleCount;

            calibrator.TryAdd(Window(CompassLabel.South, CompassLabel.West, -0.05, mixed: 2));

            Assert.Equal(before, calibrator.Result.DegreesPerWidthUnit, 9);
            Assert.Equal(countBefore, calibrator.Result.SampleCount);
        }

        [Fact]
        public void BecomesCalibratedAfterEnoughStableSamples()
        {
            DirectionCalibrator calibrator = Calibrator(minSamples: 3);

            calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18));
            calibrator.TryAdd(Window(CompassLabel.East, CompassLabel.South, -0.18));
            calibrator.TryAdd(Window(CompassLabel.South, CompassLabel.West, -0.18));

            DirectionCalibrationResult result = calibrator.Result;

            Assert.True(result.IsCalibrated);
            Assert.Equal("ok", result.Reason);
            Assert.Equal(90.0 / 0.18, result.DegreesPerWidthUnit, 6);
            Assert.Equal(0.0, result.RelativeSpread, 6);
            Assert.Equal(0.0, result.UncertaintyDeg, 6);
        }

        [Fact]
        public void UnstableScale_DoesNotCalibrate()
        {
            DirectionCalibrator calibrator = Calibrator(minSamples: 3);

            calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18));
            calibrator.TryAdd(Window(CompassLabel.East, CompassLabel.South, -0.06));
            calibrator.TryAdd(Window(CompassLabel.South, CompassLabel.West, -0.18));

            DirectionCalibrationResult result = calibrator.Result;

            Assert.False(result.IsCalibrated);
            Assert.Equal("unstable_scale", result.Reason);
            Assert.True(result.RelativeSpread > 0.25);
            Assert.True(result.UncertaintyDeg > 0);
        }

        [Fact]
        public void Reset_ClearsSamples()
        {
            DirectionCalibrator calibrator = Calibrator();
            calibrator.TryAdd(Window(CompassLabel.North, CompassLabel.East, -0.18));

            calibrator.Reset();

            Assert.Equal(0, calibrator.Result.SampleCount);
            Assert.Equal(0, calibrator.Result.RejectedCount);
            Assert.Equal("collecting", calibrator.Result.Reason);
        }
    }
}
