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
