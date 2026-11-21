using NG_bear.core.Map;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 坐标文本解析：正常格式、逗号丢失粘连、全角括号、世界编号粘连、非法帧拒绝。
    /// </summary>
    public class CoordinateTextParserTests
    {
        [Theory]
        [InlineData("米德加德·1 (4676, 4, 2412)", 4676, 4, 2412)]
        [InlineData("米德加德·1(4676,4,2412)", 4676, 4, 2412)]
        [InlineData("米德加德·1（4676，4，2412）", 4676, 4, 2412)]
        [InlineData("天空之城·2 (6660, 2, 4)", 6660, 2, 4)]
        [InlineData("(1234, 68, 567)", 1234, 68, 567)]
        public void ParsesNormalFormats(string text, int x, int z, int y)
        {
            Assert.True(CoordinateTextParser.TryParse(text, out int parsedX, out int parsedZ, out int parsedY));
            Assert.Equal(x, parsedX);
            Assert.Equal(z, parsedZ);
            Assert.Equal(y, parsedY);
        }

        [Theory]
        [InlineData("米德加德·1(4676,42412)", 4676, 4, 2412)]   // 中间逗号被 OCR 吞掉
        [InlineData("米德加德·1(46764,2412)", 4676, 4, 2412)]   // 逗号粘连到前段
        [InlineData("(6660,24)", 6660, 2, 4)]                   // 高度 2、Y=4 被粘成 24
        public void RepairsMergedNumbersWhenCommaIsLost(string text, int x, int z, int y)
        {
            Assert.True(CoordinateTextParser.TryParse(text, out int parsedX, out int parsedZ, out int parsedY));
            Assert.Equal(x, parsedX);
            Assert.Equal(z, parsedZ);
            Assert.Equal(y, parsedY);
        }

        [Theory]
        [InlineData("")]
        [InlineData("米德加德·1")]
        [InlineData("米德加德·1 (467, 4)")]          // 数字不足
        [InlineData("米德加德·1 (99999, 4, 2412)")]  // X 越界
        [InlineData("米德加德·1 (4676, 4000, 2412)")] // Z 越界
        public void RejectsInvalidText(string text)
        {
            Assert.False(CoordinateTextParser.TryParse(text, out _, out _, out _));
        }

        [Fact]
        public void RangeCheck_MatchesGameLimits()
        {
            Assert.True(CoordinateTextParser.IsInRange(0, 0, 0));
            Assert.True(CoordinateTextParser.IsInRange(9999, 999, 9999));
            Assert.False(CoordinateTextParser.IsInRange(10000, 0, 0));
            Assert.False(CoordinateTextParser.IsInRange(0, 1000, 0));
            Assert.False(CoordinateTextParser.IsInRange(0, 0, -1));
        }
    }
}
