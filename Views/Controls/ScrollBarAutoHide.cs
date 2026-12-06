using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 主窗口内的滚动条默认隐藏：鼠标进入滚动区域或发生滚动时显示，
    /// 停止滚动 1.2 秒后重新隐藏。不替换 WPF-UI 的滚动条样式。
    /// </summary>
    public static class ScrollBarAutoHide
    {
        private static readonly HashSet<ScrollViewer> Attached = new();

        /// <summary>挂到指定子树上；页面刚切换时视觉树还没生成，延迟到布局完成后再遍历</summary>
        public static void Attach(DependencyObject root)
        {
            root.Dispatcher.BeginInvoke(
                new Action(() => Walk(root)),
                DispatcherPriority.Loaded);
        }

        private static void Walk(DependencyObject node)
        {
            if (node is ScrollViewer viewer)
            {
                AttachViewer(viewer);
                return;
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                Walk(VisualTreeHelper.GetChild(node, i));
        }

        private static void AttachViewer(ScrollViewer viewer)
        {
            if (!Attached.Add(viewer)) return;

            // 平滑滚动与滚动条显隐共用同一次视觉树遍历
            SmoothScrollBehavior.Attach(viewer);

            viewer.ApplyTemplate();

            var vertical = viewer.Template?.FindName("PART_VerticalScrollBar", viewer) as ScrollBar;
            var horizontal = viewer.Template?.FindName("PART_HorizontalScrollBar", viewer) as ScrollBar;
            if (vertical == null && horizontal == null) return;

            var hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            hideTimer.Tick += (_, _) =>
            {
                hideTimer.Stop();
                if (viewer.IsMouseOver) return;
                SetOpacity(vertical, horizontal, 0);
            };

            viewer.MouseEnter += (_, _) =>
            {
                hideTimer.Stop();
                SetOpacity(vertical, horizontal, 1);
            };

            viewer.MouseLeave += (_, _) =>
            {
                hideTimer.Stop();
                hideTimer.Start();
            };

            // 滚轮 / 拖动 / 键盘滚动都会触发，期间保持可见
            viewer.ScrollChanged += (_, _) =>
            {
                SetOpacity(vertical, horizontal, 1);
                hideTimer.Stop();
                hideTimer.Start();
            };

            SetOpacity(vertical, horizontal, viewer.IsMouseOver ? 1 : 0);
        }

        private static void SetOpacity(ScrollBar? vertical, ScrollBar? horizontal, double value)
        {
            if (vertical != null) vertical.Opacity = value;
            if (horizontal != null) horizontal.Opacity = value;
        }
    }
}
