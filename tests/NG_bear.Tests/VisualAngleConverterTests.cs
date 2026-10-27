using NG_bear.core.Direction.Visual;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 像素位移 → 角度换算。未标定时必须返回 null，不能伪造度数。
    /// </summary>
    public class VisualAngleConverterTests
    {
        [Fact]
        public void Uncalibrated_ReturnsNull()
        {
            var converter = new VisualAngleConverter(horizontalFovDeg: 0, degreesPerWidthUnit: 0);

            Assert.False(converter.IsCalibrated);
            Assert.Null(converter.ToRelativeDegrees(-0.1));
        }

        [Fact]
        public void DirectCalibration_ConvertsWithClockwisePositive()
        {
            var converter = new VisualAngleConverter(0, degreesPerWidthUnit: 100);

            Assert.True(converter.IsCalibrated);
            Assert.False(converter.UsesFovModel);

            // 内容向左移动（shift 为负）= 镜头向右（顺时针）转，角度为正
            Assert.Equal(10.0, converter.ToRelativeDegrees(-0.1)!.Value, 6);
            Assert.Equal(-10.0, converter.ToRelativeDegrees(0.1)!.Value, 6);
        }

        [Fact]
        public void FovModel_UsesRectilinearApproximation()
        {
            var converter = new VisualAngleConverter(horizontalFovDeg: 90, degreesPerWidthUnit: 0);

            Assert.True(converter.UsesFovModel);

            // fov=90 时 tan(45°)=1，shift=-0.5 → atan(1)=45°
            Assert.Equal(45.0, converter.ToRelativeDegrees(-0.5)!.Value, 6);
            Assert.Equal(-45.0, converter.ToRelativeDegrees(0.5)!.Value, 6);
        }

        [Fact]
        public void Uncertainty_IsAlwaysPositive()
        {
            var direct = new VisualAngleConverter(0, degreesPerWidthUnit: 100);
            var fov = new VisualAngleConverter(horizontalFovDeg: 90, degreesPerWidthUnit: 0);

            Assert.Equal(0.5, direct.ToUncertaintyDegrees(0.005), 6);
            Assert.True(fov.ToUncertaintyDegrees(0.005) > 0);
        }

        [Fact]
        public void UncalibratedUncertainty_IsZeroNotFabricated()
        {
            var converter = new VisualAngleConverter(0, 0);

            Assert.Equal(0.0, converter.ToUncertaintyDegrees(0.01), 6);
        }
    }
}
