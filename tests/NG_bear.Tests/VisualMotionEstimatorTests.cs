using System;
using System.Drawing;
using NG_bear.core.Direction.Visual;
using OpenCvSharp;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 光流位移估计的离线验证：用已知平移的合成纹理，确认位移数值与掩码生成正确。
    /// 这是纯算法测试，不代表在真实游戏画面上的效果（实机验证由用户执行）。
    /// </summary>
    public class VisualMotionEstimatorTests
    {
        private static Mat CreateTexture(int width, int height, int seed)
        {
            var texture = new Mat(new OpenCvSharp.Size(width, height), MatType.CV_8UC1, Scalar.All(90));
            var random = new Random(seed);

            for (int i = 0; i < 160; i++)
            {
                int x = random.Next(0, Math.Max(1, width - 40));
                int y = random.Next(0, Math.Max(1, height - 40));
                var rect = new OpenCvSharp.Rect(x, y, random.Next(8, 36), random.Next(8, 36));
                byte value = (byte)random.Next(30, 220);
                Cv2.Rectangle(texture, rect, Scalar.All(value), -1);
            }

            return texture;
        }

        private static Mat Translate(Mat source, double dx, double dy)
        {
            using var matrix = new Mat(2, 3, MatType.CV_64FC1);
            matrix.Set(0, 0, 1.0);
            matrix.Set(0, 1, 0.0);
            matrix.Set(0, 2, dx);
            matrix.Set(1, 0, 0.0);
            matrix.Set(1, 1, 1.0);
            matrix.Set(1, 2, dy);

            var shifted = new Mat();
            Cv2.WarpAffine(source, shifted, matrix, source.Size(),
                InterpolationFlags.Linear, BorderTypes.Replicate);
            return shifted;
        }

        [Fact]
        public void PureTranslation_IsMeasuredInPixels()
        {
            using Mat previous = CreateTexture(480, 270, 1234);
            using Mat current = Translate(previous, 7.0, 3.0);
            using Mat mask = VisualMotionEstimator.CreateMask(
                previous.Size(), Array.Empty<Rectangle>());

            VisualMotionResult result = new VisualMotionEstimator().Estimate(previous, current, mask);

            Assert.True(result.IsValid, result.Reason);
            Assert.InRange(result.ShiftPx, 6.0, 8.0);
            Assert.InRange(result.ShiftNorm, 6.0 / 480, 8.0 / 480);
            Assert.True(result.InlierRatio > 0.8);
            Assert.True(result.ResidualPx < 1.0);
        }

        [Fact]
        public void StationaryFrame_ProducesNearZeroShift()
        {
            using Mat previous = CreateTexture(480, 270, 77);
            using Mat current = previous.Clone();
            using Mat mask = VisualMotionEstimator.CreateMask(
                previous.Size(), Array.Empty<Rectangle>());

            VisualMotionResult result = new VisualMotionEstimator().Estimate(previous, current, mask);

            Assert.True(result.IsValid, result.Reason);
            Assert.InRange(result.ShiftPx, -0.5, 0.5);
        }

        [Fact]
        public void ToSample_KeepsCountsInCorrectOrder()
        {
            var result = new VisualMotionResult
            {
                IsValid = true,
                FeatureCount = 200,
                MatchedCount = 150,
                InlierCount = 120,
                ResidualPx = 0.7,
                ShiftNorm = 0.02,
                SpreadPx = 1.25
            };

            VisualMotionSample sample = result.ToSample(120);

            Assert.Equal(200, sample.FeatureCount);
            Assert.Equal(150, sample.MatchedCount);
            Assert.Equal(120, sample.InlierCount);
            Assert.Equal(0.7, sample.ResidualPx, 6);
            Assert.Equal(0.02, sample.ShiftNorm, 6);
            Assert.Equal(120, sample.GapMs);
            Assert.Equal(1.25, sample.SpreadPx, 6);
            Assert.Equal(0.8, sample.InlierRatio, 6);
        }

        [Fact]
        public void DifferentialMotion_SplitsIntoLeftAndRightShifts()
        {
            // 左半画面整体右移 6px、右半画面整体左移 6px：
            // 这不是一次旋转，而是两股相反运动（或遮挡/UI 动画）。
            // 诊断字段必须能看出左、右半画面位移方向相反，且离散度明显变大。
            using Mat previous = CreateTexture(480, 270, 4242);
            using Mat shiftedRight = Translate(previous, 6.0, 0.0);
            using Mat shiftedLeft = Translate(previous, -6.0, 0.0);

            using Mat current = shiftedRight.Clone();
            var rightHalf = new OpenCvSharp.Rect(240, 0, 240, 270);
            using (var source = new Mat(shiftedLeft, rightHalf))
            using (var target = new Mat(current, rightHalf))
            {
                source.CopyTo(target);
            }

            using Mat mask = VisualMotionEstimator.CreateMask(
                previous.Size(), Array.Empty<Rectangle>());

            VisualMotionResult result = new VisualMotionEstimator().Estimate(previous, current, mask);

            Assert.InRange(result.LeftShiftPx, 4.5, 7.5);
            Assert.InRange(result.RightShiftPx, -7.5, -4.5);
            Assert.True(result.SpreadPx > 2.0,
                $"左右两半运动方向相反时离散度应明显变大，实际 {result.SpreadPx}");
            Assert.True(result.OppositeRatio > 0.25,
                $"应检测到大量反向运动，实际 {result.OppositeRatio}");

            // 端到端：这种帧必须被门控判为「多股运动」，不能当成一次正常转动
            VisualMotionDecision decision = VisualMotionGate.Evaluate(result.ToSample(100));
            Assert.False(decision.IsValid);
            Assert.Equal("mixed_motion", decision.Reason);
        }

        [Fact]
        public void MaskedArea_IsExcludedFromFeatures()
        {
            using Mat mask = VisualMotionEstimator.CreateMask(
                new OpenCvSharp.Size(100, 50),
                new[] { new Rectangle(10, 10, 20, 20) });

            Assert.Equal(0, mask.At<byte>(15, 15));
            Assert.Equal(255, mask.At<byte>(5, 5));
            Assert.Equal(255, mask.At<byte>(40, 80));
        }
    }
}
