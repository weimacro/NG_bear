using NG_bear.core.Overlay;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 可拖动 / 可缩放的悬浮面板（参考 BetterGI 的 AdjustableOverlayItem）。
    ///
    /// 用法：放进一个 Canvas 里，给一个 LayoutKey，设置 4 个比例属性即可。
    /// 平时（IsEditEnabled=false）不接收鼠标事件，点击直接落到游戏上；
    /// 编辑模式下拖动面板本体移动、拖右下角缩放，松手后抛出 LayoutCommitted 由调用方持久化。
    /// 面板自己监听画布尺寸变化来换算比例，因此换分辨率 / 改窗口大小都不会跑偏。
    /// </summary>
    public class OverlayPanel : ContentControl
    {
        public static readonly DependencyProperty LayoutKeyProperty =
            DependencyProperty.Register(
                nameof(LayoutKey), typeof(string), typeof(OverlayPanel),
                new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty IsEditEnabledProperty =
            DependencyProperty.Register(
                nameof(IsEditEnabled), typeof(bool), typeof(OverlayPanel),
                new PropertyMetadata(false, OnIsEditEnabledChanged));

        public static readonly DependencyProperty IsMovableProperty =
            DependencyProperty.Register(
                nameof(IsMovable), typeof(bool), typeof(OverlayPanel),
                new PropertyMetadata(true, OnEditCapabilityChanged));

        public static readonly DependencyProperty IsResizableProperty =
            DependencyProperty.Register(
                nameof(IsResizable), typeof(bool), typeof(OverlayPanel),
                new PropertyMetadata(true, OnEditCapabilityChanged));

        /// <summary>
        /// 非编辑态是否也接收鼠标。账号 HUD 这类带按钮 / 输入框的面板要设为 true；
        /// 日志这类纯展示面板保持 false，让点击穿透到游戏。
        /// </summary>
        public static readonly DependencyProperty IsInteractiveProperty =
            DependencyProperty.Register(
                nameof(IsInteractive), typeof(bool), typeof(OverlayPanel),
                new PropertyMetadata(false, OnIsInteractiveChanged));

        public static readonly DependencyProperty LeftRatioProperty =
            DependencyProperty.Register(
                nameof(LeftRatio), typeof(double), typeof(OverlayPanel),
                new PropertyMetadata(0.0, OnRatioChanged));

        public static readonly DependencyProperty TopRatioProperty =
            DependencyProperty.Register(
                nameof(TopRatio), typeof(double), typeof(OverlayPanel),
                new PropertyMetadata(0.0, OnRatioChanged));

        public static readonly DependencyProperty WidthRatioProperty =
            DependencyProperty.Register(
                nameof(WidthRatio), typeof(double), typeof(OverlayPanel),
                new PropertyMetadata(0.2, OnRatioChanged));

        public static readonly DependencyProperty HeightRatioProperty =
            DependencyProperty.Register(
                nameof(HeightRatio), typeof(double), typeof(OverlayPanel),
                new PropertyMetadata(0.2, OnRatioChanged));

        /// <summary>
        /// 锁定为正方形：地图这类内容必须等比缩放的面板设为 true。
        /// 拖动右下角时只取一个边长（水平/垂直增量取平均），宽高始终相等。
        /// </summary>
        public static readonly DependencyProperty KeepAspectRatioProperty =
            DependencyProperty.Register(
                nameof(KeepAspectRatio), typeof(bool), typeof(OverlayPanel),
                new PropertyMetadata(false, OnRatioChanged));

        /// <summary>布局标识：存进 OverlayLayoutStore 的 key</summary>
        public string LayoutKey
        {
            get => (string)GetValue(LayoutKeyProperty);
            set => SetValue(LayoutKeyProperty, value);
        }

        /// <summary>是否处于布局编辑模式：只有编辑时才显示虚线框和拖拽手柄</summary>
        public bool IsEditEnabled
        {
            get => (bool)GetValue(IsEditEnabledProperty);
            set => SetValue(IsEditEnabledProperty, value);
        }

        /// <summary>是否允许拖动（位置受限的 HUD 设为 false）</summary>
        public bool IsMovable
        {
            get => (bool)GetValue(IsMovableProperty);
            set => SetValue(IsMovableProperty, value);
        }

        /// <summary>是否允许缩放（尺寸由内容决定的 HUD 设为 false）</summary>
        public bool IsResizable
        {
            get => (bool)GetValue(IsResizableProperty);
            set => SetValue(IsResizableProperty, value);
        }

        /// <summary>非编辑态是否也接收鼠标（带按钮 / 输入框的面板设为 true）</summary>
        public bool IsInteractive
        {
            get => (bool)GetValue(IsInteractiveProperty);
            set => SetValue(IsInteractiveProperty, value);
        }

        public double LeftRatio
        {
            get => (double)GetValue(LeftRatioProperty);
            set => SetValue(LeftRatioProperty, value);
        }

        public double TopRatio
        {
            get => (double)GetValue(TopRatioProperty);
            set => SetValue(TopRatioProperty, value);
        }

        public double WidthRatio
        {
            get => (double)GetValue(WidthRatioProperty);
            set => SetValue(WidthRatioProperty, value);
        }

        public double HeightRatio
        {
            get => (double)GetValue(HeightRatioProperty);
            set => SetValue(HeightRatioProperty, value);
        }

        /// <summary>是否锁定宽高相等（地图面板使用）</summary>
        public bool KeepAspectRatio
        {
            get => (bool)GetValue(KeepAspectRatioProperty);
            set => SetValue(KeepAspectRatioProperty, value);
        }

        /// <summary>拖动 / 缩放结束：把最终比例抛给调用方保存</summary>
        public event Action<OverlayLayout>? LayoutCommitted;

        /// <summary>进入编辑模式瞬间的布局快照，用于「取消本次调整」</summary>
        public OverlayLayout EditStartLayout { get; private set; } = OverlayLayout.Default;

        /// <summary>恢复本次编辑开始时的布局（不会自动写回 OverlayLayoutStore，由调用方保存）</summary>
        public void RevertToEditStart()
        {
            SetLayout(EditStartLayout);
        }

        private Thumb? _moveThumb;
        private Thumb? _resizeThumb;
        private FrameworkElement? _canvas;

        // 拖动 / 缩放的起点快照。
        // 不能在每个 DragDelta 里拿 ActualWidth 累加：WPF 的布局在输入事件之后才刷新，
        // 一次拖动里可能连着来好几个 DragDelta，ActualWidth 还是旧值，尺寸就会算歪。
        // 这里在 DragStarted 时记下起点，后面只累计增量。
        private double _dragStartLeft;
        private double _dragStartTop;
        private double _dragStartWidth;
        private double _dragStartHeight;
        private double _dragDeltaX;
        private double _dragDeltaY;

        public OverlayPanel()
        {
            IsTabStop = false;
            Focusable = false;
            // 默认不参与命中测试：平时整层点击穿透到游戏，只有编辑模式才接收鼠标。
            // IsInteractive=true 的面板（账号 HUD）例外。
            UpdateHitTest();
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;

            Loaded += (_, _) =>
            {
                AttachCanvas();
                ArrangeFromRatio();
            };
            Unloaded += (_, _) => DetachCanvas();
        }

        /// <summary>一次性套用一组比例（启动时从 OverlayLayoutStore 读取）</summary>
        public void SetLayout(OverlayLayout layout)
        {
            var clamped = layout.Clamp();
            LeftRatio = clamped.Left;
            TopRatio = clamped.Top;
            WidthRatio = clamped.Width;
            HeightRatio = clamped.Height;
            ArrangeFromRatio();
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            if (_moveThumb != null)
            {
                _moveThumb.DragStarted -= OnDragStarted;
                _moveThumb.DragDelta -= OnMoveDelta;
                _moveThumb.DragCompleted -= OnDragCompleted;
            }
            if (_resizeThumb != null)
            {
                _resizeThumb.DragStarted -= OnDragStarted;
                _resizeThumb.DragDelta -= OnResizeDelta;
                _resizeThumb.DragCompleted -= OnDragCompleted;
            }

            _moveThumb = GetTemplateChild("PART_MoveThumb") as Thumb;
            _resizeThumb = GetTemplateChild("PART_ResizeThumb") as Thumb;

            if (_moveThumb != null)
            {
                _moveThumb.DragStarted += OnDragStarted;
                _moveThumb.DragDelta += OnMoveDelta;
                _moveThumb.DragCompleted += OnDragCompleted;
            }
            if (_resizeThumb != null)
            {
                _resizeThumb.DragStarted += OnDragStarted;
                _resizeThumb.DragDelta += OnResizeDelta;
                _resizeThumb.DragCompleted += OnDragCompleted;
            }

            UpdateTemplateParts();
        }

        private static void OnIsEditEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not OverlayPanel panel) return;

            bool edit = (bool)e.NewValue;
            if (edit)
            {
                // 进入编辑前先记一份布局，取消调整时恢复到这里
                panel.EditStartLayout = new OverlayLayout(
                    panel.LeftRatio, panel.TopRatio, panel.WidthRatio, panel.HeightRatio);
            }

            panel.UpdateHitTest();
            Panel.SetZIndex(panel, edit ? 100 : 0);
            panel.UpdateTemplateParts();
            if (!edit)
                panel.ArrangeFromRatio();
        }

        private static void OnEditCapabilityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            (d as OverlayPanel)?.UpdateTemplateParts();
        }

        private static void OnIsInteractiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            (d as OverlayPanel)?.UpdateHitTest();
        }

        /// <summary>面板是否接收鼠标：编辑态一律接收，非编辑态取决于 IsInteractive</summary>
        private void UpdateHitTest()
        {
            IsHitTestVisible = IsEditEnabled || IsInteractive;
        }

        /// <summary>
        /// 按「编辑中 + 是否允许拖动 / 缩放」决定手柄和虚线框的显示。
        /// 位置受限的面板（IsMovable=false）不出现拖动层；
        /// 尺寸由内容决定的面板（IsResizable=false）不出现缩放手柄。
        /// </summary>
        private void UpdateTemplateParts()
        {
            bool editing = IsEditEnabled;

            if (_moveThumb != null)
                _moveThumb.Visibility = editing && IsMovable ? Visibility.Visible : Visibility.Collapsed;
            if (_resizeThumb != null)
                _resizeThumb.Visibility = editing && IsResizable ? Visibility.Visible : Visibility.Collapsed;

            if (GetTemplateChild("EditFrame") is UIElement frame)
                frame.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void OnRatioChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            (d as OverlayPanel)?.ArrangeFromRatio();
        }

        private void AttachCanvas()
        {
            DetachCanvas();
            if (Parent is not FrameworkElement canvas) return;

            _canvas = canvas;
            canvas.SizeChanged += OnCanvasSizeChanged;
        }

        private void DetachCanvas()
        {
            if (_canvas == null) return;
            _canvas.SizeChanged -= OnCanvasSizeChanged;
            _canvas = null;
        }

        private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
        {
            ArrangeFromRatio();
        }

        /// <summary>把比例换算成像素位置 / 尺寸（Canvas 的坐标系是 DIP，比例换算天然适配缩放）</summary>
        private void ArrangeFromRatio()
        {
            if (_canvas == null || _canvas.ActualWidth <= 0 || _canvas.ActualHeight <= 0)
                return;

            double left = LeftRatio * _canvas.ActualWidth;
            double top = TopRatio * _canvas.ActualHeight;
            Canvas.SetLeft(this, left);
            Canvas.SetTop(this, top);

            double minWidth = double.IsNaN(MinWidth) ? 0 : MinWidth;
            double minHeight = double.IsNaN(MinHeight) ? 0 : MinHeight;

            double width = Math.Max(minWidth, WidthRatio * _canvas.ActualWidth);
            double height = Math.Max(minHeight, HeightRatio * _canvas.ActualHeight);

            if (KeepAspectRatio)
            {
                // 以宽度比例为基准算边长，再夹到画布剩余空间内，保证永远是正方形
                double minSide = Math.Max(minWidth, minHeight);
                double maxSide = Math.Min(_canvas.ActualWidth - left, _canvas.ActualHeight - top);
                double side = Math.Min(Math.Max(width, minSide), Math.Max(minSide, maxSide));

                Width = side;
                Height = side;
            }
            else
            {
                Width = width;
                Height = height;
            }
        }

        private void OnDragStarted(object sender, DragStartedEventArgs e)
        {
            if (_canvas == null) return;

            _dragStartLeft = Canvas.GetLeft(this);
            _dragStartTop = Canvas.GetTop(this);
            if (double.IsNaN(_dragStartLeft)) _dragStartLeft = 0;
            if (double.IsNaN(_dragStartTop)) _dragStartTop = 0;

            _dragStartWidth = double.IsNaN(Width) ? ActualWidth : Width;
            _dragStartHeight = double.IsNaN(Height) ? ActualHeight : Height;

            _dragDeltaX = 0;
            _dragDeltaY = 0;
        }

        private void OnMoveDelta(object sender, DragDeltaEventArgs e)
        {
            if (!IsEditEnabled || !IsMovable || _canvas == null) return;

            _dragDeltaX += e.HorizontalChange;
            _dragDeltaY += e.VerticalChange;

            double maxLeft = Math.Max(0, _canvas.ActualWidth - ActualWidth);
            double maxTop = Math.Max(0, _canvas.ActualHeight - ActualHeight);

            Canvas.SetLeft(this, Math.Clamp(_dragStartLeft + _dragDeltaX, 0, maxLeft));
            Canvas.SetTop(this, Math.Clamp(_dragStartTop + _dragDeltaY, 0, maxTop));
        }

        private void OnResizeDelta(object sender, DragDeltaEventArgs e)
        {
            if (!IsEditEnabled || !IsResizable || _canvas == null) return;

            _dragDeltaX += e.HorizontalChange;
            _dragDeltaY += e.VerticalChange;

            double minWidth = double.IsNaN(MinWidth) ? 0 : MinWidth;
            double minHeight = double.IsNaN(MinHeight) ? 0 : MinHeight;

            if (KeepAspectRatio)
            {
                // 地图等需要保持等边的面板：横竖增量取平均，宽高始终同时变化
                double minSide = Math.Max(minWidth, minHeight);
                double maxSide = Math.Max(minSide, Math.Min(
                    _canvas.ActualWidth - _dragStartLeft,
                    _canvas.ActualHeight - _dragStartTop));

                double side = _dragStartWidth + (_dragDeltaX + _dragDeltaY) / 2;
                side = Math.Clamp(side, minSide, maxSide);

                Width = side;
                Height = side;
                return;
            }

            double maxWidth = Math.Max(minWidth, _canvas.ActualWidth - _dragStartLeft);
            double maxHeight = Math.Max(minHeight, _canvas.ActualHeight - _dragStartTop);

            Width = Math.Clamp(_dragStartWidth + _dragDeltaX, minWidth, maxWidth);
            Height = Math.Clamp(_dragStartHeight + _dragDeltaY, minHeight, maxHeight);
        }

        private void OnDragCompleted(object sender, DragCompletedEventArgs e)
        {
            if (!IsEditEnabled || _canvas == null) return;
            if (string.IsNullOrWhiteSpace(LayoutKey)) return;

            double width = double.IsNaN(Width) ? ActualWidth : Width;
            double height = double.IsNaN(Height) ? ActualHeight : Height;
            if (width <= 0 || height <= 0) return;

            var layout = new OverlayLayout(
                Canvas.GetLeft(this) / _canvas.ActualWidth,
                Canvas.GetTop(this) / _canvas.ActualHeight,
                width / _canvas.ActualWidth,
                height / _canvas.ActualHeight).Clamp();

            // 关键：先把新比例写回依赖属性，再抛事件保存。
            // 只存文件不更新 DP 的话，退出编辑时 OnIsEditEnabledChanged 会调用
            // ArrangeFromRatio，用旧比例把面板弹回原位置 / 原尺寸，看起来就是「改了没生效」。
            SetLayout(layout);

            LayoutCommitted?.Invoke(layout);
        }
    }
}
