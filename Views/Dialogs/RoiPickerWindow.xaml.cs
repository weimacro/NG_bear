using NG_bear.core.Platform;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using static NG_bear.core.Platform.NativeMethods;
using Point = System.Windows.Point;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;

namespace NG_bear.Views.Dialogs
{
    /// <summary>
    /// ROI 框选：盖在游戏客户区上的一层半透明窗口，拖出一个矩形后换算成相对比例。
    ///
    /// 关键点：窗口用 SetWindowPos 按「客户区物理像素」摆放，比例则用窗口自身的
    /// ActualWidth / ActualHeight 计算，因此不依赖 DPI 换算，也不会因为缩放算错。
    /// </summary>
    public partial class RoiPickerWindow : Window
    {
        private const double MinSize = 4;

        private Point _origin;
        private Rect _selection;
        private bool _dragging;

        private RoiPickerWindow()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
        }

        /// <summary>框选结果（相对客户区的比例）；用户取消或没选到有效区域时返回 null。</summary>
        public RectangleF? Result { get; private set; }

        /// <summary>在指定游戏窗口的客户区上打开框选层。</summary>
        public static RectangleF? Pick(Window? owner, IntPtr gameHwnd)
        {
            if (gameHwnd == IntPtr.Zero) return null;
            if (!TryGetClientScreenRect(gameHwnd, out Rectangle area)) return null;

            var window = new RoiPickerWindow();

            if (owner != null && owner.IsVisible && !ReferenceEquals(owner, window))
                window.Owner = owner;

            window.SourceInitialized += (_, _) => window.PlaceOver(area);

            return window.ShowDialog() == true ? window.Result : null;
        }

        private void PlaceOver(Rectangle area)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            // -1 = HWND_TOPMOST；不传 NOACTIVATE，否则拿不到 Esc / Enter
            SetWindowPos(hwnd, new IntPtr(-1), area.X, area.Y, area.Width, area.Height, 0);
        }

        private static bool TryGetClientScreenRect(IntPtr hwnd, out Rectangle area)
        {
            area = Rectangle.Empty;

            if (!GetClientRectNative(hwnd, out RECT client)) return false;

            var origin = new POINT { X = 0, Y = 0 };
            if (!ClientToScreenNative(hwnd, ref origin)) return false;

            int width = client.Right - client.Left;
            int height = client.Bottom - client.Top;
            if (width <= 0 || height <= 0) return false;

            area = new Rectangle(origin.X, origin.Y, width, height);
            return true;
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount >= 2)
            {
                Confirm();
                return;
            }

            _origin = e.GetPosition(Root);
            _dragging = true;
            Root.CaptureMouse();
            Selection.Visibility = Visibility.Visible;
            UpdateSelection(_origin);
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;

            UpdateSelection(e.GetPosition(Root));
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;

            _dragging = false;
            Root.ReleaseMouseCapture();
            UpdateSelection(e.GetPosition(Root));
        }

        private void UpdateSelection(Point current)
        {
            double x = Math.Min(_origin.X, current.X);
            double y = Math.Min(_origin.Y, current.Y);
            double width = Math.Abs(current.X - _origin.X);
            double height = Math.Abs(current.Y - _origin.Y);

            _selection = new Rect(x, y, width, height);

            Canvas.SetLeft(Selection, x);
            Canvas.SetTop(Selection, y);
            Selection.Width = width;
            Selection.Height = height;

            RoiText.Text = Describe();
        }

        private string Describe()
        {
            if (Root.ActualWidth <= 0 || Root.ActualHeight <= 0) return "比例 0,0,0,0";

            double w = Root.ActualWidth;
            double h = Root.ActualHeight;

            return $"比例 {_selection.X / w:0.###},{_selection.Y / h:0.###},"
                + $"{_selection.Width / w:0.###},{_selection.Height / h:0.###}"
                + $"（{_selection.Width:0}×{_selection.Height:0} 像素）";
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
                return;
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Confirm();
            }
        }

        private void OnCancelClick(object sender, MouseButtonEventArgs e)
        {
            DialogResult = false;
        }

        private void Confirm()
        {
            if (_selection.Width < MinSize || _selection.Height < MinSize) return;

            double width = Root.ActualWidth;
            double height = Root.ActualHeight;
            if (width <= 0 || height <= 0) return;

            Result = new RectangleF(
                Clamp((float)(_selection.X / width)),
                Clamp((float)(_selection.Y / height)),
                Clamp((float)(_selection.Width / width)),
                Clamp((float)(_selection.Height / height)));

            DialogResult = true;
        }

        private static float Clamp(float value) => Math.Clamp(value, 0f, 1f);
    }
}
