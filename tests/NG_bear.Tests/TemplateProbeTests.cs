using NG_bear.core.Recognition;
using NG_bear.core.Vision;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 通用模板探测器：连续帧确认、迟滞、局部搜索窗口收敛。
    /// 这些行为以前散落在各识别器里，现在必须由测试锁住，避免以后又各自实现一套。
    /// </summary>
    public class TemplateProbeTests
    {
        private static TemplateProbe CreateProbe(
            Mat template,
            int confirmHit = 1,
            int confirmMiss = 1,
            double adaptiveScale = 0,
            IReadOnlyList<double>? scales = null,
            RectangleF? roi = null,
            bool useRuntimeScale = false)
            => new(new TemplateProbeConfig
            {
                Image = template,
                Roi = roi,
                Threshold = 0.8,
                ConfirmHitFrames = confirmHit,
                ConfirmMissFrames = confirmMiss,
                AdaptiveSearchScale = adaptiveScale,
                Scales = scales ?? Array.Empty<double>(),
                UseRuntimeScale = useRuntimeScale,
            });

        [Fact]
        public void LastAndLastBounds_AreFullFrameCoordinates()
        {
            using var template = Template(20, 20);
            using var frame = new Mat(200, 200, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher(0.9);
            var probe = CreateProbe(template, roi: new RectangleF(0.5f, 0.5f, 0.5f, 0.5f));

            probe.Tick(frame, matcher);

            // FakeMatcher 返回 ROI 内 (10,20)，加 ROI 偏移 (100,100)
            Assert.Equal(110, probe.Last.X);
            Assert.Equal(120, probe.Last.Y);
            Assert.Equal(20, probe.Last.Width);
            Assert.Equal(20, probe.Last.Height);
            Assert.Equal(new Rectangle(110, 120, 20, 20), probe.LastBounds);

            probe.Dispose();
        }

        [Fact]
        public void ConfirmHitFrames_RequiresConsecutiveHits()
        {
            using var template = Template(20, 20);
            using var frame = new Mat(200, 200, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher(0.9, 0.9, 0.9);
            var probe = CreateProbe(template, confirmHit: 2);

            Assert.False(probe.Tick(frame, matcher));   // 第 1 帧命中但未达确认数
            Assert.False(probe.IsHit);

            Assert.True(probe.Tick(frame, matcher));    // 第 2 帧才翻转
            Assert.True(probe.IsHit);

            Assert.False(probe.Tick(frame, matcher));   // 已稳定，不再重复通知
            Assert.True(probe.IsHit);

            probe.Dispose();
        }

        [Fact]
        public void ConfirmMissFrames_KeepsHitUntilConsecutiveMisses()
        {
            using var template = Template(20, 20);
            using var frame = new Mat(200, 200, MatType.CV_8UC3, Scalar.All(0));
            // 命中 → 未命中 → 未命中
            var matcher = new FakeMatcher(0.9, 0.1, 0.1);
            var probe = CreateProbe(template, confirmMiss: 2);

            probe.Tick(frame, matcher);
            Assert.True(probe.IsHit);

            Assert.False(probe.Tick(frame, matcher));   // 第 1 次未命中，保持命中
            Assert.True(probe.IsHit);

            Assert.True(probe.Tick(frame, matcher));    // 第 2 次未命中才翻转
            Assert.False(probe.IsHit);

            probe.Dispose();
        }

        [Fact]
        public void AdaptiveSearch_ConvergesThenResetsToFullFrame()
        {
            using var template = Template(20, 20);
            using var frame = new Mat(200, 200, MatType.CV_8UC3, Scalar.All(0));
            // 命中，随后连续 3 帧未命中
            var matcher = new FakeMatcher(0.9, 0.1, 0.1, 0.1, 0.9);
            var probe = CreateProbe(template, adaptiveScale: 3);

            probe.Tick(frame, matcher);
            Assert.Equal(200, matcher.LastWidth); // 首帧全图定位

            probe.Tick(frame, matcher);
            Assert.True(matcher.LastWidth < 200); // 命中后收敛到局部窗口

            probe.Tick(frame, matcher); // 局部窗口连续未命中 1
            probe.Tick(frame, matcher); // 连续未命中 3 次，窗口在这一帧结束时作废

            probe.Tick(frame, matcher); // 重新回到全图定位
            Assert.Equal(200, matcher.LastWidth);

            probe.Dispose();
        }

        [Fact]
        public void UseRuntimeScale_UsesViewportScale()
        {
            using var template = Template(20, 20);
            using var small = new Mat(533, 952, MatType.CV_8UC3, Scalar.All(0));
            using var reference = new Mat(1067, 1904, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher(0.9, 0.9);
            var probe = CreateProbe(template, useRuntimeScale: true);

            probe.Tick(small, matcher);
            Assert.Equal(10, matcher.LastTemplateWidth); // 20 * 0.5

            probe.Tick(reference, matcher);
            Assert.Equal(20, matcher.LastTemplateWidth); // 参考尺寸回到原模板

            probe.Dispose();
        }

        [Fact]
        public void Scales_UsesResizedTemplate()
        {
            using var template = Template(20, 20);
            using var frame = new Mat(200, 200, MatType.CV_8UC3, Scalar.All(0));
            var matcher = new FakeMatcher(0.9);
            var probe = CreateProbe(template, scales: new[] { 0.5 });

            probe.Tick(frame, matcher);

            Assert.Equal(10, matcher.LastTemplateWidth); // 20 * 0.5
            Assert.True(probe.IsHit);

            probe.Dispose();
        }

        private static Mat Template(int width, int height)
            => new(height, width, MatType.CV_8UC3, Scalar.All(1));

        private sealed class FakeMatcher : ITemplateMatcher
        {
            private readonly Queue<double> _confidences;

            public FakeMatcher(params double[] confidences)
            {
                _confidences = new Queue<double>(confidences);
            }

            public int LastWidth { get; private set; }
            public int LastTemplateWidth { get; private set; }

            public MatchResult Find(
                Mat bigImage,
                Mat templateImage,
                double threshold = 0.8)
            {
                LastWidth = bigImage.Width;
                LastTemplateWidth = templateImage.Width;

                double confidence = _confidences.Count > 0 ? _confidences.Dequeue() : 0;
                return new MatchResult
                {
                    IsFound = confidence >= threshold,
                    Confidence = confidence,
                    X = 10,
                    Y = 20,
                };
            }
        }
    }
}
