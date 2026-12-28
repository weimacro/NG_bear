using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 拖动排序时的浮动缩略图：显示被抓取那一行的截图，跟着鼠标移动。
    /// 只负责绘制与定位；范围限制由调用方按列表尺寸换算。
    /// </summary>
    public sealed class DragGhostAdorner : Adorner
    {
        // 略低于不透明，让下面列表的移动仍然可见
        private const double GhostOpacity = 0.9;

        private readonly ImageSource _snapshot;
        private Point _position;

        public DragGhostAdorner(UIElement adornedElement, ImageSource snapshot, Size ghostSize)
            : base(adornedElement)
        {
            _snapshot = snapshot;
            GhostSize = ghostSize;
            IsHitTestVisible = false;
            Visibility = Visibility.Collapsed;
        }

        /// <summary>缩略图尺寸（DIP），调用方用它做边界钳制</summary>
        public Size GhostSize { get; }

        public void ShowAt(Point position)
        {
            _position = position;
            Visibility = Visibility.Visible;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            if (_snapshot == null) return;

            drawingContext.PushOpacity(GhostOpacity);
            drawingContext.DrawImage(_snapshot, new Rect(_position, GhostSize));
            drawingContext.Pop();
        }
    }
}
