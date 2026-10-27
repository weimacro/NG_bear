using NG_bear.core.Direction;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 日志格式化：OCR 置信度必须保留足够精度，
    /// 否则 0.9996 会被四舍五入成 1，看起来像「写死的成功标记」。
    /// </summary>
    public class DirectionLogTests
    {
        [Fact]
        public void FormatConfidence_KeepsFourDecimals()
        {
            Assert.Equal("0.9996", DirectionLog.FormatConfidence(0.9996f));
            Assert.Equal("0.6100", DirectionLog.FormatConfidence(0.61f));
            Assert.Equal("1.0000", DirectionLog.FormatConfidence(1.0f));
            Assert.Equal("0.0000", DirectionLog.FormatConfidence(0.0f));
        }
    }
}
