using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 主窗口内的平滑滚动：滚轮输入先累积到目标位置，再按显示器实际刷新率插值逼近。
    /// 只接管鼠标滚轮；滚动条拖动、键盘翻页保持系统行为。
    /// </summary>
    public static class SmoothScrollBehavior
    {
        private const double ReferenceFrameMs = 1000.0 / 60.0; // 插值系数对应的基准帧长
        private const double PixelsPerLine = 16.0;    // 系统「每次滚动行数」换算成像素时的单行高度
        private const double Interpolation = 0.2;     // 每个基准帧向目标逼近的比例
        private const double MaxSpeed = 1500.0;       // 每秒最大滚动像素，防止一次大幅滚轮把内容甩飞
        private const double MinStep = 0.3;           // 小于该距离直接对齐并停止

        private static readonly HashSet<ScrollViewer> Attached = new();

        private sealed class ScrollState
        {
            public double Current;
            public double Target;
            public bool Running;
            public long LastFrameTick;
            public EventHandler? RenderingHandler;
        }

        public static void Attach(ScrollViewer viewer)
        {
            if (viewer == null || !Attached.Add(viewer)) return;

            var state = new ScrollState();

            viewer.PreviewMouseWheel += (_, e) => OnWheel(viewer, state, e);
            viewer.PreviewMouseDown += (_, _) =>
            {
                // 用户拖滚动条时立刻交还控制权，避免动画和拖动互相拉扯
                state.Target = viewer.VerticalOffset;
                Stop(viewer, state);
            };

            viewer.Unloaded += (_, _) => Stop(viewer, state);
        }

        private static void OnWheel(ScrollViewer viewer, ScrollState state, MouseWheelEventArgs e)
        {
            // 嵌套滚动容器：滚轮交给鼠标下最近的滚动区域处理
            if (FindNearestViewer(e.OriginalSource as DependencyObject) != viewer) return;

            if (viewer.ScrollableHeight <= 0 || e.Delta == 0) return;

            e.Handled = true;

            // 一格滚轮对应 Windows「每次滚动行数」设置；高精度滚轮的不足一格增量按比例换算
            double step = -e.Delta / 120.0 * GetNotchPixels(viewer);

            if (!state.Running)
            {
                state.Current = viewer.VerticalOffset;
                state.Target = Clamp(state.Current + step, 0, viewer.ScrollableHeight);
                Start(viewer, state);
                return;
            }

            state.Target = Clamp(state.Target + step, 0, viewer.ScrollableHeight);
        }

        private static void Start(ScrollViewer viewer, ScrollState state)
        {
            if (state.Running) return;

            state.Running = true;
            state.LastFrameTick = Environment.TickCount64;
            state.RenderingHandler = (_, _) => OnFrame(viewer, state);
            CompositionTarget.Rendering += state.RenderingHandler;
        }

        private static void Stop(ScrollViewer viewer, ScrollState state)
        {
            if (!state.Running) return;

            state.Running = false;
            if (state.RenderingHandler != null)
            {
                CompositionTarget.Rendering -= state.RenderingHandler;
                state.RenderingHandler = null;
            }

            // 滚动结束后把目标对齐到实际位置，下一轮滚轮从当前位置继续
            state.Target = viewer.VerticalOffset;
        }

        private static void OnFrame(ScrollViewer viewer, ScrollState state)
        {
            long now = Environment.TickCount64;

            // 不限制帧率：每个合成帧都推进，按真实帧间隔换算插值比例，
            // 这样 60/120/144Hz 显示器的时间手感一致，也不会在高刷屏上跳帧。
            double elapsedMs = Math.Max(1.0, now - state.LastFrameTick);
            state.LastFrameTick = now;

            double delta = state.Target - state.Current;
            if (Math.Abs(delta) <= MinStep)
            {
                state.Current = state.Target;
                viewer.ScrollToVerticalOffset(state.Current);
                Stop(viewer, state);
                return;
            }

            double blend = 1 - Math.Pow(1 - Interpolation, elapsedMs / ReferenceFrameMs);

            // 单帧位移按真实帧间隔限速：滚轮连击时目标会累积很远，不限制会一下甩到底
            double maxStep = MaxSpeed * elapsedMs / 1000.0;
            state.Current += Clamp(delta * blend, -maxStep, maxStep);
            viewer.ScrollToVerticalOffset(Clamp(state.Current, 0, viewer.ScrollableHeight));
        }

        /// <summary>
        /// 一格滚轮要滚多少像素：按系统「每次滚动行数」换算；
        /// 系统设置为「整页滚动」时（-1）用视口高度。
        /// </summary>
        private static double GetNotchPixels(ScrollViewer viewer)
        {
            int lines = SystemParameters.WheelScrollLines;

            if (lines < 0) return Math.Max(PixelsPerLine, viewer.ViewportHeight);
            return Math.Max(1, lines) * PixelsPerLine;
        }

        private static ScrollViewer? FindNearestViewer(DependencyObject? node)
        {
            while (node != null)
            {
                if (node is ScrollViewer viewer) return viewer;
                node = VisualTreeHelper.GetParent(node);
            }

            return null;
        }

        private static double Clamp(double value, double min, double max)
            => value < min ? min : value > max ? max : value;
    }
}
