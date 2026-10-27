using System;
using System.Collections.Generic;
using System.Drawing;
using NG_bear.core.Overlay;

namespace NG_bear.core.Direction.Visual
{
    /// <summary>
    /// 视觉分析的排除区域（客户区坐标）。
    ///
    /// 必须排除的东西分两类：
    ///   1. NG_bear 自己的悬浮面板（日志面板、地图面板及其箭头）：它们是屏幕固定 UI，
    ///      而且盖在游戏画面上，光流会把面板内部的静止内容当成「没有转动」；
    ///   2. 游戏自身的固定 UI：顶部状态条（方向 HUD、坐标）、底部快捷栏、中心准星。
    ///      这些像素在两帧之间完全不动，会把全图位移中位数整体拉向 0。
    ///
    /// 只做矩形集合计算，不创建 Mat，便于单元测试。
    /// </summary>
    public static class VisualMaskBuilder
    {
        public static List<Rectangle> BuildExcludedRects(
            Size clientSize,
            IEnumerable<OverlayLayout>? overlayPanels = null)
        {
            var rects = new List<Rectangle>();
            if (clientSize.Width <= 0 || clientSize.Height <= 0) return rects;

            int width = clientSize.Width;
            int height = clientSize.Height;

            // 顶部状态条：方向 HUD + 坐标行
            int topHeight = (int)Math.Round(height * DirectionSettings.VisualTopBandRatio);
            if (topHeight > 0)
                rects.Add(new Rectangle(0, 0, width, Math.Min(topHeight, height)));

            // 底部快捷键 / 聊天区域
            int bottomHeight = (int)Math.Round(height * DirectionSettings.VisualBottomBandRatio);
            if (bottomHeight > 0)
            {
                int top = Math.Max(0, height - bottomHeight);
                rects.Add(new Rectangle(0, top, width, height - top));
            }

            // 中心准星
            int half = DirectionSettings.VisualCrosshairHalfSize;
            if (half > 0)
            {
                int size = half * 2;
                int cx = width / 2;
                int cy = height / 2;
                rects.Add(Clamp(new Rectangle(cx - half, cy - half, size, size), clientSize));
            }

            // NG_bear 悬浮面板（按比例换算成客户区像素，再向外扩张避免阴影/圆角残留）
            if (overlayPanels != null)
            {
                int padding = DirectionSettings.VisualOverlayPaddingPx;
                foreach (OverlayLayout layout in overlayPanels)
                {
                    OverlayLayout clamped = layout.Clamp();
                    int x = (int)Math.Round(clamped.Left * width);
                    int y = (int)Math.Round(clamped.Top * height);
                    int w = (int)Math.Round(clamped.Width * width);
                    int h = (int)Math.Round(clamped.Height * height);

                    var rect = Rectangle.FromLTRB(x - padding, y - padding, x + w + padding, y + h + padding);
                    rects.Add(Clamp(rect, clientSize));
                }
            }

            return rects;
        }

        /// <summary>把矩形夹进画面；完全越界的返回空矩形，由调用方跳过。</summary>
        private static Rectangle Clamp(Rectangle rect, Size bounds)
        {
            int left = Math.Max(0, rect.Left);
            int top = Math.Max(0, rect.Top);
            int right = Math.Min(bounds.Width, rect.Right);
            int bottom = Math.Min(bounds.Height, rect.Bottom);

            if (right <= left || bottom <= top) return Rectangle.Empty;
            return Rectangle.FromLTRB(left, top, right, bottom);
        }
    }
}
