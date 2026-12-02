using NG_bear.core.Vision;
using OpenCvSharp;
using System;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 缩放模板缓存：同一模板 + 归一化尺度只缩放一次，超限清空，释放后拒绝访问。
    /// </summary>
    public class ScaledTemplateCacheTests
    {
        [Fact]
        public void GetScaled_ScaleOne_ReturnsOriginalWithoutCaching()
        {
            using var template = CreateTemplate();
            using var cache = new ScaledTemplateCache();

            Mat scaled = cache.GetScaled(template, 1.0);

            Assert.Same(template, scaled);
            Assert.Equal(0, cache.Count);
        }

        [Fact]
        public void GetScaled_SameNormalizedScale_ReusesEntry()
        {
            using var template = CreateTemplate();
            using var cache = new ScaledTemplateCache();

            Mat first = cache.GetScaled(template, 0.9301);
            Mat second = cache.GetScaled(template, 0.9304);

            Assert.Same(first, second);
            Assert.Equal(1, cache.Count);
            Assert.Equal(19, first.Width);   // 20 * 0.930 = 18.6 → 19
            Assert.Equal(9, first.Height);   // 10 * 0.930 = 9.3 → 9
        }

        [Fact]
        public void GetScaled_DifferentScales_CreateSeparateEntries()
        {
            using var template = CreateTemplate();
            using var cache = new ScaledTemplateCache();

            Mat a = cache.GetScaled(template, 0.93);
            Mat b = cache.GetScaled(template, 0.85);

            Assert.NotSame(a, b);
            Assert.Equal(2, cache.Count);
        }

        [Fact]
        public void GetScaled_ExceedsCapacity_ClearsOldEntries()
        {
            using var template = CreateTemplate();
            using var cache = new ScaledTemplateCache(maxEntries: 2);

            Mat first = cache.GetScaled(template, 0.9);
            cache.GetScaled(template, 0.8);
            cache.GetScaled(template, 0.7);

            Assert.Equal(1, cache.Count);
            Assert.Throws<ObjectDisposedException>(() => first.Empty());
        }

        [Fact]
        public void Dispose_ThenGetScaled_Throws()
        {
            using var template = CreateTemplate();
            var cache = new ScaledTemplateCache();
            cache.Dispose();

            Assert.Throws<ObjectDisposedException>(() => cache.GetScaled(template, 0.9));
        }

        [Fact]
        public void GetScaled_InvalidScale_Throws()
        {
            using var template = CreateTemplate();
            using var cache = new ScaledTemplateCache();

            Assert.Throws<ArgumentOutOfRangeException>(() => cache.GetScaled(template, 0));
        }

        private static Mat CreateTemplate()
            => new(10, 20, MatType.CV_8UC3, Scalar.All(64));
    }
}
