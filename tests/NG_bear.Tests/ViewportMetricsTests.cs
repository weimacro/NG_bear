using NG_bear.core.Vision;
using OpenCvSharp;
using Xunit;

namespace NG_bear.Tests
{
    public class ViewportMetricsTests
    {
        [Theory]
        [InlineData(1904, 1067, 1.000000, 1.000000, 1.000000)]
        [InlineData(1771, 993, 0.930147, 0.930647, 0.930147)]
        [InlineData(1280, 720, 0.672269, 0.674789, 0.672269)]
        [InlineData(2560, 1440, 1.344538, 1.349578, 1.344538)]
        public void FromFrame_ComputesRawAndPrimaryScales(
            int width,
            int height,
            double expectedScaleX,
            double expectedScaleY,
            double expectedPrimaryScale)
        {
            using var frame = new Mat(height, width, MatType.CV_8UC3, Scalar.All(0));

            ViewportMetrics metrics = ViewportMetrics.FromFrame(frame);

            Assert.Equal(width, metrics.ClientWidth);
            Assert.Equal(height, metrics.ClientHeight);
            Assert.Equal(expectedScaleX, metrics.ScaleX, 6);
            Assert.Equal(expectedScaleY, metrics.ScaleY, 6);
            Assert.Equal(expectedPrimaryScale, metrics.PrimaryScale, 6);
            Assert.False(metrics.IsClamped);
        }

        [Theory]
        [InlineData(1600, 900, 0.840336)]
        [InlineData(1920, 1080, 1.008403)]
        public void CommonResolutions_AreNotSuspect(
            int width, int height, double expectedPrimaryScale)
        {
            using var frame = new Mat(height, width, MatType.CV_8UC3, Scalar.All(0));

            ViewportMetrics metrics = ViewportMetrics.FromFrame(frame);

            Assert.Equal(expectedPrimaryScale, metrics.PrimaryScale, 6);
            Assert.False(metrics.IsClamped);
            Assert.False(metrics.IsAspectMismatch);
            Assert.False(metrics.IsSuspect);
        }

        [Fact]
        public void NonProportionalSize_FlagsAspectMismatch()
        {
            // 1771×1080：ScaleX≈0.9301，ScaleY≈1.0122，偏差约 8.8%
            using var frame = new Mat(1080, 1771, MatType.CV_8UC3, Scalar.All(0));

            ViewportMetrics metrics = ViewportMetrics.FromFrame(frame);

            Assert.True(metrics.AspectDeviation > 0.01);
            Assert.True(metrics.IsAspectMismatch);
            Assert.True(metrics.IsSuspect);
            Assert.Contains("suspect=True", metrics.Describe(), StringComparison.Ordinal);
            Assert.Contains("aspect=", metrics.Describe(), StringComparison.Ordinal);
        }

        [Fact]
        public void ReferenceDescription_UsesCaptureReferenceSize()
        {
            Assert.Equal("参考画面：1904x1067", ViewportMetrics.ReferenceDescription);
        }

        [Fact]
        public void BelowSupportedRange_ClampsPrimaryButKeepsRawValues()
        {
            using var frame = new Mat(300, 500, MatType.CV_8UC3, Scalar.All(0));

            ViewportMetrics metrics = ViewportMetrics.FromFrame(frame);

            Assert.Equal(500 / 1904.0, metrics.ScaleX, 6);
            Assert.Equal(300 / 1067.0, metrics.ScaleY, 6);
            Assert.Equal(500 / 1904.0, metrics.RawPrimaryScale, 6);
            Assert.Equal(ViewportMetrics.MinSupportedScale, metrics.PrimaryScale);
            Assert.True(metrics.IsClamped);
            Assert.Contains("raw=0.2626", metrics.Describe(), StringComparison.Ordinal);
            Assert.Contains("primary=0.5000", metrics.Describe(), StringComparison.Ordinal);
            Assert.Contains("clamped=True", metrics.Describe(), StringComparison.Ordinal);
        }

        [Fact]
        public void AboveSupportedRange_ClampsPrimaryButKeepsRawValues()
        {
            using var frame = new Mat(6000, 8000, MatType.CV_8UC3, Scalar.All(0));

            ViewportMetrics metrics = ViewportMetrics.FromFrame(frame);

            Assert.Equal(8000 / 1904.0, metrics.ScaleX, 6);
            Assert.Equal(6000 / 1067.0, metrics.ScaleY, 6);
            Assert.Equal(8000 / 1904.0, metrics.RawPrimaryScale, 6);
            Assert.Equal(ViewportMetrics.MaxSupportedScale, metrics.PrimaryScale);
            Assert.True(metrics.IsClamped);
            Assert.Contains("raw=4.2017", metrics.Describe(), StringComparison.Ordinal);
            Assert.Contains("primary=2.5000", metrics.Describe(), StringComparison.Ordinal);
            Assert.Contains("clamped=True", metrics.Describe(), StringComparison.Ordinal);
        }
    }
}
