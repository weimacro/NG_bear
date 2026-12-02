using NG_bear.core.Recognition;
using NG_bear.core.Vision;
using OpenCvSharp;
using System.Drawing;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 比例 ROI 匹配：像素换算 / 裁剪偏移 / 非法区域，是三个识别器共用的基础工具。
    /// </summary>
    public class RoiMatcherTests
    {
        [Fact]
        public void Crop_ConvertsRelativeRoiToPixels()
        {
            using var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(0));

            using Mat? roi = RoiMatcher.Crop(
                frame, new RectangleF(0.10f, 0.20f, 0.30f, 0.40f), out int offsetX, out int offsetY);

            Assert.NotNull(roi);
            Assert.Equal(20, offsetX);
            Assert.Equal(20, offsetY);
            Assert.Equal(60, roi!.Width);
            Assert.Equal(40, roi.Height);
        }

        [Fact]
        public void Crop_EmptyRoi_ReturnsNull()
        {
            using var frame = new Mat(100, 100, MatType.CV_8UC3, Scalar.All(0));

            using Mat? roi = RoiMatcher.Crop(frame, new RectangleF(0f, 0f, 0f, 0f), out _, out _);

            Assert.Null(roi);
        }

        [Fact]
        public void Find_WithoutRoi_UsesWholeFrame()
        {
            using var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(0));
            using var template = new Mat(10, 10, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher();

            RoiMatcher.Find(frame, template, null, 0.8, matcher);

            Assert.Equal(200, matcher.LastWidth);
            Assert.Equal(100, matcher.LastHeight);
        }

        [Fact]
        public void Find_WithRoi_SearchesCroppedArea()
        {
            using var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(0));
            using var template = new Mat(10, 10, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher();

            RoiMatcher.Find(frame, template, new RectangleF(0.5f, 0.5f, 0.5f, 0.5f), 0.8, matcher);

            Assert.Equal(100, matcher.LastWidth);
            Assert.Equal(50, matcher.LastHeight);
        }

        [Fact]
        public void Find_WithScale_ResizesTemplateBeforeMatching()
        {
            using var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(0));
            using var template = new Mat(20, 10, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher();

            RoiMatcher.Find(frame, template, null, 0.8, 0.5, matcher);

            Assert.Equal(5, matcher.LastTemplateWidth);
            Assert.Equal(10, matcher.LastTemplateHeight);
        }

        [Fact]
        public void Find_WithRoi_ReturnsFullFrameCoordinatesAndSize()
        {
            using var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(0));
            using var template = new Mat(10, 20, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher { ResultX = 5, ResultY = 7 };

            MatchResult result = RoiMatcher.Find(
                frame, template, new RectangleF(0.5f, 0.5f, 0.5f, 0.5f), 0.8, matcher);

            Assert.Equal(105, result.X);   // 5 + ROI 偏移 100
            Assert.Equal(57, result.Y);    // 7 + ROI 偏移 50
            Assert.Equal(20, result.Width);
            Assert.Equal(10, result.Height);
            Assert.Equal(new Rectangle(105, 57, 20, 10), result.Bounds);
        }

        [Fact]
        public void Find_WithRoiAndScale_ReturnsFullFrameCoordinatesAndScaledSize()
        {
            using var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(0));
            using var template = new Mat(10, 20, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher { ResultX = 3, ResultY = 4 };

            MatchResult result = RoiMatcher.Find(
                frame, template, new RectangleF(0.5f, 0.5f, 0.5f, 0.5f), 0.8, 0.5, matcher);

            Assert.Equal(103, result.X);
            Assert.Equal(54, result.Y);
            Assert.Equal(10, result.Width);   // 20 * 0.5
            Assert.Equal(5, result.Height);   // 10 * 0.5
            Assert.Equal(new Rectangle(103, 54, 10, 5), result.Bounds);
        }

        [Fact]
        public void Find_WithCache_ReusesScaledTemplateAcrossCalls()
        {
            using var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(0));
            using var template = new Mat(20, 10, MatType.CV_8UC3, Scalar.All(0));
            using var cache = new ScaledTemplateCache();
            var matcher = new FakeMatcher();

            RoiMatcher.Find(frame, template, null, 0.8, 0.5, matcher, cache);
            Mat first = matcher.LastTemplate!;
            RoiMatcher.Find(frame, template, null, 0.8, 0.5, matcher, cache);

            Assert.Same(first, matcher.LastTemplate);
            Assert.Equal(1, cache.Count);
            Assert.Equal(5, first.Width);
            Assert.Equal(10, first.Height);
        }

        [Fact]
        public void FindNormalized_UpscalesRoiAndMapsHitBackToCurrentFrame()
        {
            using var template = CreatePattern(20, 10, seed: 1);
            using var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.All(40));

            // 当前帧按 0.5 尺度渲染：模板实际只有 10×5，放在 (130, 40)
            using var icon = new Mat();
            Cv2.Resize(template, icon, new OpenCvSharp.Size(10, 5), 0, 0, InterpolationFlags.Linear);
            using (var target = new Mat(frame, new Rect(130, 40, 10, 5)))
                icon.CopyTo(target);

            MatchResult result = RoiMatcher.FindNormalized(
                frame, template,
                new RectangleF(0.5f, 0.2f, 0.3f, 0.4f),
                threshold: 0.8,
                scale: 0.5,
                new OpenCvTemplateMatcher());

            Assert.True(result.IsFound);
            Assert.InRange(result.X, 129, 131);
            Assert.InRange(result.Y, 39, 41);
            Assert.Equal(10, result.Width);
            Assert.Equal(5, result.Height);
            Assert.True(result.Confidence >= 0.8);
        }

        private static Mat CreatePattern(int width, int height, int seed)
        {
            var mat = new Mat(height, width, MatType.CV_8UC3);
            var random = new Random(seed);

            for (int y = 0; y < height; y += 2)
            {
                for (int x = 0; x < width; x += 2)
                {
                    var color = new Scalar(
                        random.Next(0, 256), random.Next(0, 256), random.Next(0, 256));
                    Cv2.Rectangle(mat, new Rect(x, y, 2, 2), color, -1);
                }
            }

            return mat;
        }

        private sealed class FakeMatcher : ITemplateMatcher
        {
            public int LastWidth { get; private set; }
            public int LastHeight { get; private set; }
            public int LastTemplateWidth { get; private set; }
            public int LastTemplateHeight { get; private set; }
            public Mat? LastTemplate { get; private set; }
            public int ResultX { get; set; }
            public int ResultY { get; set; }

            public MatchResult Find(Mat bigImage, Mat templateImage,
                double threshold = 0.8)
{
                LastWidth = bigImage.Width;
                LastHeight = bigImage.Height;
                LastTemplateWidth = templateImage.Width;
                LastTemplateHeight = templateImage.Height;
                LastTemplate = templateImage;
                return new MatchResult
                {
                    IsFound = true,
                    X = ResultX,
                    Y = ResultY,
                    Width = templateImage.Width,
                    Height = templateImage.Height,
                    Confidence = 1.0,
                };
            }
        }
    }
}
