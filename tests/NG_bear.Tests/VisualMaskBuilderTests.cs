using System.Collections.Generic;
using System.Drawing;
using NG_bear.core.Direction;
using NG_bear.core.Direction.Visual;
using NG_bear.core.Overlay;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>
    /// 视觉分析的排除区域：顶部状态条、底部快捷栏、准星，以及 NG_bear 自己的悬浮面板。
    /// 这些区域里的像素两帧之间不动，混进光流会把位移中位数拉向 0。
    /// </summary>
    public class VisualMaskBuilderTests
    {
        [Fact]
        public void EmptyClientSize_ProducesNoRects()
        {
            Assert.Empty(VisualMaskBuilder.BuildExcludedRects(new Size(0, 0)));
            Assert.Empty(VisualMaskBuilder.BuildExcludedRects(new Size(-5, 10)));
        }

        [Fact]
        public void FixedUiBands_AreExcluded()
        {
            var client = new Size(1904, 1067);
            List<Rectangle> rects = VisualMaskBuilder.BuildExcludedRects(client);

            int topHeight = (int)Math.Round(1067 * DirectionSettings.VisualTopBandRatio);
            int bottomHeight = (int)Math.Round(1067 * DirectionSettings.VisualBottomBandRatio);

            Assert.Contains(rects, r => r.Top == 0 && r.Height == topHeight && r.Width == 1904);
            Assert.Contains(rects, r => r.Bottom == 1067 && r.Height == bottomHeight);

            int half = DirectionSettings.VisualCrosshairHalfSize;
            Assert.Contains(rects, r => r.Contains(1904 / 2, 1067 / 2) &&
                                        r.Width == half * 2 && r.Height == half * 2);
        }

        [Fact]
        public void OverlayPanels_AreConvertedAndPadded()
        {
            var client = new Size(1000, 800);
            var panel = new OverlayLayout(0.5, 0.5, 0.2, 0.1);

            List<Rectangle> rects = VisualMaskBuilder.BuildExcludedRects(
                client, new List<OverlayLayout> { panel });

            int padding = DirectionSettings.VisualOverlayPaddingPx;
            Rectangle expected = Rectangle.FromLTRB(
                500 - padding, 400 - padding, 700 + padding, 480 + padding);

            Assert.Contains(rects, r => r == expected);
        }

        [Fact]
        public void OverlayPanelOutsideClient_IsClamped()
        {
            var client = new Size(1000, 800);
            var panel = new OverlayLayout(0.94, 0.94, 0.06, 0.06);

            List<Rectangle> rects = VisualMaskBuilder.BuildExcludedRects(
                client, new List<OverlayLayout> { panel });

            foreach (Rectangle rect in rects)
            {
                Assert.True(rect.Left >= 0 && rect.Top >= 0);
                Assert.True(rect.Right <= client.Width && rect.Bottom <= client.Height);
            }
        }
    }
}
