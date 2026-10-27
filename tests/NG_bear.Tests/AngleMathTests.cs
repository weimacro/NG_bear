using NG_bear.core.Direction;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 角度归一化与最短角差：所有方向逻辑的基础，0°/360° 附近最容易出错。
    /// </summary>
    public class AngleMathTests
    {
        [Theory]
        [InlineData(0.0, 0.0)]
        [InlineData(360.0, 0.0)]
        [InlineData(720.0, 0.0)]
        [InlineData(-1.0, 359.0)]
        [InlineData(-370.0, 350.0)]
        [InlineData(725.0, 5.0)]
        [InlineData(89.5, 89.5)]
        public void Normalize360_ReturnsExpected(double input, double expected)
        {
            Assert.Equal(expected, AngleMath.Normalize360(input), 6);
        }

        [Theory]
        [InlineData(10.0, 350.0, -20.0)]
        [InlineData(350.0, 10.0, 20.0)]
        [InlineData(0.0, 180.0, -180.0)]
        [InlineData(180.0, 0.0, -180.0)]
        [InlineData(45.0, 45.0, 0.0)]
        [InlineData(359.0, 1.0, 2.0)]
        public void ShortestDelta_ReturnsSignedShortest(double from, double to, double expected)
        {
            Assert.Equal(expected, AngleMath.ShortestDelta(from, to), 6);
        }

        [Fact]
        public void Lerp_CrossesZeroWithoutTakingLongWay()
        {
            Assert.Equal(0.0, AngleMath.Lerp(350.0, 10.0, 0.5), 6);
            Assert.Equal(0.0, AngleMath.Lerp(10.0, 350.0, 0.5), 6);
        }

        [Fact]
        public void Add_NormalizesResult()
        {
            Assert.Equal(10.0, AngleMath.Add(350.0, 20.0), 6);
            Assert.Equal(350.0, AngleMath.Add(10.0, -20.0), 6);
        }
    }
}
