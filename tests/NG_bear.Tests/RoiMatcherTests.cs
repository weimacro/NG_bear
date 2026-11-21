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

        private sealed class FakeMatcher : ITemplateMatcher
        {
            public int LastWidth { get; private set; }
            public int LastHeight { get; private set; }

            public MatchResult Find(Mat bigImage, Mat templateImage,
                double threshold = 0.8, TemplateMatchModes mode = TemplateMatchModes.CCoeffNormed)
            {
                LastWidth = bigImage.Width;
                LastHeight = bigImage.Height;
                return new MatchResult { IsFound = true, Confidence = 1.0 };
            }
        }
    }
}
