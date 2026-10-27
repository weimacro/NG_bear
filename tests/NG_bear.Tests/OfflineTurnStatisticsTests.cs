using System;
using System.Collections.Generic;
using System.Linq;
using NG_bear.core.Direction;
using NG_bear.core.Direction.Visual;
using NG_bear.Tests.Offline;
using OpenCvSharp;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 可自动回归的统计指标：左右转符号一致率、幅度对称性、标定就绪条件。
    /// 这里的结果来自合成画面，只证明算法内部一致，不代表真实游戏精度。
    /// </summary>
    public class OfflineTurnStatisticsTests
    {
        private static double RunTurn(int seed, double dxPerFrame, int frames = 5)
        {
            using Mat baseTexture = ImageFactory.Texture(seed: seed);
            using var harness = new OfflineDirectionHarness();

            Mat? previous = null;
            for (int k = 1; k <= frames; k++)
            {
                Mat current = ImageFactory.Translate(baseTexture, dxPerFrame * k);
                if (previous == null) harness.PushStill(current, 0);
                else harness.PushFrame(previous, current, 100L * k);

                previous?.Dispose();
                previous = current;
            }

            previous?.Dispose();
            return harness.AccumulatedShiftNorm;
        }

        [Fact]
        public void SyntheticTurns_HaveConsistentSignsAndComparableMagnitude()
        {
            var lefts = new List<double>();
            var rights = new List<double>();

            for (int i = 0; i < 5; i++)
            {
                lefts.Add(RunTurn(4000 + i, 6));
                rights.Add(RunTurn(4100 + i, -6));
            }

            int agreeing = lefts.Count(v => v > 0) + rights.Count(v => v < 0);
            double signAgreement = agreeing / 10.0;
            double leftMean = lefts.Average();
            double rightMean = Math.Abs(rights.Average());
            double asymmetry = Math.Abs(leftMean - rightMean) /
                               Math.Max(1e-9, (leftMean + rightMean) / 2.0);

            MetricsRecorder.Record("turn_sign_agreement", signAgreement);
            MetricsRecorder.Record("turn_left_mean_norm", leftMean);
            MetricsRecorder.Record("turn_right_mean_norm", rightMean);
            MetricsRecorder.Record("turn_asymmetry", asymmetry);

            Assert.Equal(1.0, signAgreement, 9);
            Assert.True(asymmetry < 0.30,
                $"左右转幅度差异过大：左 {leftMean:0.0000} / 右 {rightMean:0.0000}，差异 {asymmetry:0.00}");
        }

        [Fact]
        public void CalibrationFromSyntheticAnchors_BecomesReadyWithStableScale()
        {
            var calibrator = new DirectionCalibrator(minSamples: 5);

            // 5 个相邻标签切换样本，累计位移一致（±5% 抖动，模拟真实测量误差）
            double[] deltas = { -0.200, -0.198, -0.202, -0.199, -0.201 };
            for (int i = 0; i < deltas.Length; i++)
            {
                calibrator.TryAdd(new CalibrationWindow
                {
                    From = CompassLabel.North,
                    To = CompassLabel.East,
                    ShiftBefore = 0.0,
                    ShiftAfter = deltas[i],
                    Frames = 20,
                    DurationMs = 1200,
                    SteadyBefore = true,
                    SteadyAfter = true,
                    ObservedAtMs = 1000 + i * 2000
                });
            }

            DirectionCalibrationResult result = calibrator.Result;

            MetricsRecorder.Record("cal_samples", result.SampleCount);
            MetricsRecorder.Record("cal_rejections", result.RejectedCount);
            MetricsRecorder.Record("cal_ready", result.IsCalibrated);
            MetricsRecorder.Record("cal_k_deg_per_width", result.DegreesPerWidthUnit);
            MetricsRecorder.Record("cal_relative_spread", result.RelativeSpread);

            Assert.True(result.IsCalibrated, result.Reason);
            Assert.InRange(result.DegreesPerWidthUnit, 440.0, 460.0);
            Assert.True(result.RelativeSpread < DirectionSettings.CalibrationMaxRelativeSpread);
        }

        [Fact]
        public void DirtyCalibrationWindows_AreRejectedAndRecorded()
        {
            var calibrator = new DirectionCalibrator(minSamples: 5);

            CalibrationAttempt[] attempts =
            {
                calibrator.TryAdd(Window(mixed: 2)),
                calibrator.TryAdd(Window(frames: 6, durationMs: 300)),
                calibrator.TryAdd(Window(steady: false))
            };

            MetricsRecorder.Record("cal_dirty_rejections", attempts.Count(a => !a.Accepted));
            MetricsRecorder.Record("cal_dirty_samples", calibrator.Result.SampleCount);

            Assert.All(attempts, a => Assert.False(a.Accepted));
            Assert.Equal(0, calibrator.Result.SampleCount);
        }

        private static CalibrationWindow Window(
            int mixed = 0, int frames = 20, long durationMs = 1200, bool steady = true)
            => new()
            {
                From = CompassLabel.North,
                To = CompassLabel.East,
                ShiftBefore = 0.0,
                ShiftAfter = -0.2,
                Frames = frames,
                DurationMs = durationMs,
                MixedMotionFrames = mixed,
                SteadyBefore = steady,
                SteadyAfter = steady,
                ObservedAtMs = 2000
            };
    }
}
