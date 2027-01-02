using NG_bear.core.Inventory;
using NG_bear.core.Window;
using System;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.Views.Windows
{
    /// <summary>
    /// 纯视觉模式「物品追踪」的游戏画面高亮层：只负责在游戏客户区上框出匹配需求材料的格子，
    /// 鼠标完全穿透、不抢焦点；定位与显隐由 InventoryOverlayCoordinator 驱动。
    /// </summary>
    public partial class InventoryHighlightWindow : Window
    {
        private readonly IWindowManager _windowManager;
        private bool _visible;

        public InventoryHighlightWindow(IWindowManager windowManager)
        {
            InitializeComponent();
            _windowManager = windowManager;
        }

        public void InitializeHidden()
        {
            InputMethod.SetIsInputMethodEnabled(this, false);
            if (!IsVisible) Show();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetHudStyles(hwnd);
                _windowManager.SetNoActivate(hwnd, true);
                _windowManager.SetClickThrough(hwnd, true);
            }

            Hide();
            _visible = false;
            Opacity = 0;
        }

        /// <summary>按游戏客户区屏幕物理像素铺满并绘制高亮格子。</summary>
        public void ShowHighlights(ItemTrackingSummary summary, Rectangle client)
        {
            if (client.Width <= 0 || client.Height <= 0 || summary.FrameWidth <= 0 || summary.FrameHeight <= 0)
            {
                HideHighlights();
                return;
            }

            if (!IsVisible) Show();
            _visible = true;

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowPos(hwnd, IntPtr.Zero, client.X, client.Y, client.Width, client.Height,
                    SWP_NOZORDER | SWP_NOACTIVATE);
            }

            double dpiX = 1.0, dpiY = 1.0;
            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            }
            catch
            {
                // 窗口未完成初始化时按 1.0 处理
            }

            double sx = client.Width / (double)summary.FrameWidth;
            double sy = client.Height / (double)summary.FrameHeight;

            RootCanvas.Children.Clear();
            RootCanvas.Width = client.Width / dpiX;
            RootCanvas.Height = client.Height / dpiY;

            foreach (TrackedCellHighlight cell in summary.Highlights)
            {
                if (cell.Width <= 0 || cell.Height <= 0) continue;

                double x = cell.Left * sx / dpiX;
                double y = cell.Top * sy / dpiY;
                double w = cell.Width * sx / dpiX;
                double h = cell.Height * sy / dpiY;

                var marker = new Border
                {
                    Width = w,
                    Height = h,
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 196, 0)),
                    BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(30, 255, 196, 0)),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(marker, x);
                Canvas.SetTop(marker, y);

                var label = new Border
                {
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(210, 0, 0, 0)),
                    CornerRadius = new CornerRadius(2),
                    Padding = new Thickness(3, 1, 3, 1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 2),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = $"{cell.DisplayName} ×{cell.RequiredQuantity}",
                        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 230, 140)),
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                    },
                };
                marker.Child = label;

                RootCanvas.Children.Add(marker);
            }

            Opacity = 1;
        }

        public void HideHighlights()
        {
            if (!_visible && !IsVisible) return;
            _visible = false;
            RootCanvas.Children.Clear();
            Opacity = 0;
            if (IsVisible) Hide();
        }
    }
}
