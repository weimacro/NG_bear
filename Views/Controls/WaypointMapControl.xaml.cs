using NG_bear.core.Map;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using NG_bear.Views.Assets;

namespace NG_bear.Views.Controls
{
    /// <summary>
    /// 静态地图预览：把一组标点按游戏坐标映射到控件实际宽高上。
    /// 支持滚轮缩放（1x-5x）和按住左键拖动，平移始终被钳制在地图范围内。
    /// </summary>
    public partial class WaypointMapControl : UserControl
    {
        // 控件还没完成布局时先按这个尺寸估一个位置，SizeChanged 后会被覆盖
        private const double FallbackSize = 500.0;

        // 缩放范围：1x 为原始大小（同时作为缩小下限），最大 5x
        private const double MinZoom = 1.0;
        private const double MaxZoom = 5.0;
        private const double ZoomPerNotch = 1.25;

        // 路径线宽：按缩放反向换算，放大后屏幕上仍是同样粗细；1x 时加粗一点更醒目
        private const double PathThickness = 4.0;

        private double _zoom = MinZoom;

        // 缩放倍率浮层：鼠标停留超过这个时长才显示，快速划过时不闪
        private const int ZoomBadgeHoverDelayMs = 220;

        private readonly DispatcherTimer _zoomBadgeTimer = new()
        {
            Interval = TimeSpan.FromMilliseconds(ZoomBadgeHoverDelayMs)
        };

        // 拖动状态：起点和按下时的平移量
        private bool _panning;
        private Point _panStart;
        private double _panStartX;
        private double _panStartY;

        public static readonly DependencyProperty WorldNameProperty =
            DependencyProperty.Register(
                nameof(WorldName),
                typeof(string),
                typeof(WaypointMapControl),
                new PropertyMetadata(string.Empty, OnWorldNameChanged));

        public static readonly DependencyProperty MapSizeProperty =
            DependencyProperty.Register(
                nameof(MapSize),
                typeof(double),
                typeof(WaypointMapControl),
                new PropertyMetadata(10000.0, OnMapSizeChanged));

        public static readonly DependencyProperty WaypointsProperty =
            DependencyProperty.Register(
                nameof(Waypoints),
                typeof(List<Waypoint>),
                typeof(WaypointMapControl),
                new PropertyMetadata(null, OnWaypointsChanged));

        public static readonly DependencyProperty PathPointsProperty =
            DependencyProperty.Register(
                nameof(PathPoints),
                typeof(IReadOnlyList<WaypointPathPoint>),
                typeof(WaypointMapControl),
                new PropertyMetadata(null, OnWaypointsChanged));

        public static readonly DependencyProperty SelectedWaypointIdProperty =
            DependencyProperty.Register(
                nameof(SelectedWaypointId),
                typeof(Guid?),
                typeof(WaypointMapControl),
                new PropertyMetadata(null, OnSelectedWaypointChanged));

        /// <summary>当前世界名，用来挑选地图底图</summary>
        public string WorldName
        {
            get => (string)GetValue(WorldNameProperty);
            set => SetValue(WorldNameProperty, value);
        }

        /// <summary>当前世界的地图边长（坐标范围 0..MapSize），由调用方按世界切换</summary>
        public double MapSize
        {
            get => (double)GetValue(MapSizeProperty);
            set => SetValue(MapSizeProperty, value);
        }

        public List<Waypoint>? Waypoints
        {
            get => (List<Waypoint>?)GetValue(WaypointsProperty);
            set => SetValue(WaypointsProperty, value);
        }

        /// <summary>选中标点的录制路径（世界坐标），为空则不画</summary>
        public IReadOnlyList<WaypointPathPoint>? PathPoints
        {
            get => (IReadOnlyList<WaypointPathPoint>?)GetValue(PathPointsProperty);
            set => SetValue(PathPointsProperty, value);
        }

        /// <summary>列表里选中的标点；对应标记会放大并加描边，为空则全部恢复普通样式</summary>
        public Guid? SelectedWaypointId
        {
            get => (Guid?)GetValue(SelectedWaypointIdProperty);
            set => SetValue(SelectedWaypointIdProperty, value);
        }

        /// <summary>缩放倍率变化（1x~5x）；外部需要跟随显示时可订阅。</summary>
        public event Action<double>? ZoomChanged;

        public ObservableCollection<WaypointDisplay> DisplayWaypoints { get; } = new();

        public WaypointMapControl()
        {
            InitializeComponent();
            DataContext = this;

            UpdateBackground();

            // 首次显示和之后每次改窗口大小都要重算，否则标点会停在旧比例上；
            // 尺寸变化后平移区间也跟着变，顺手再钳制一次
            SizeChanged += (_, _) =>
            {
                UpdatePositions();
                SetTranslate(MapTranslate.X, MapTranslate.Y);
            };

            MouseWheel += OnMouseWheel;
            MouseLeftButtonDown += OnMouseLeftButtonDown;
            MouseLeftButtonUp += OnMouseLeftButtonUp;
            MouseMove += OnMouseMove;
            LostMouseCapture += (_, _) => EndPan();

            // 鼠标每次经过地图都显示一次倍率；停够 220ms 才出，快速划过不闪
            MouseEnter += (_, _) =>
            {
                _zoomBadgeTimer.Stop();
                _zoomBadgeTimer.Start();
            };

            MouseLeave += (_, _) =>
            {
                _zoomBadgeTimer.Stop();
                HideZoomBadge();
            };

            _zoomBadgeTimer.Tick += (_, _) =>
            {
                _zoomBadgeTimer.Stop();
                ShowZoomBadgeNow();
            };
        }

        private static void OnWorldNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is WaypointMapControl control)
            {
                control.UpdateBackground();

                // 换世界就是换一张图，缩放和拖动回到初始状态
                control.ResetView();
            }
        }

        /// <summary>有底图的世界显示整张地图截图，并隐藏经纬网格</summary>
        private void UpdateBackground()
        {
            var image = MapBackgrounds.Load(WorldName);

            BackgroundImage.Source = image;
            BackgroundImage.Visibility = image != null ? Visibility.Visible : Visibility.Collapsed;
            GridLayer.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void OnMapSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is WaypointMapControl control) control.UpdatePositions();
        }

        private static void OnWaypointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is WaypointMapControl control) control.UpdatePositions();
        }

        private static void OnSelectedWaypointChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not WaypointMapControl control) return;

            foreach (WaypointDisplay item in control.DisplayWaypoints)
                item.IsSelected = control.SelectedWaypointId != null &&
                                  item.Id == control.SelectedWaypointId;
        }

        private void UpdatePositions()
        {
            double mapSize = MapSize > 0 ? MapSize : 10000.0;
            double w = ActualWidth > 0 ? ActualWidth : FallbackSize;
            double h = ActualHeight > 0 ? ActualHeight : FallbackSize;

            UpdatePath(w, h, mapSize);

            DisplayWaypoints.Clear();
            if (Waypoints == null) return;

            foreach (var wp in Waypoints)
            {
                // X 映射到宽度；游戏 Y 向上为正、屏幕 Y 向下为正，所以要翻转
                double uiX = (wp.X / mapSize) * w;
                double uiY = (1.0 - (wp.Y / mapSize)) * h;

                DisplayWaypoints.Add(new WaypointDisplay
                {
                    Id = wp.Id,
                    IsSelected = SelectedWaypointId == wp.Id,
                    Name = wp.Name,
                    IconImage = WaypointIcons.LoadIcon(wp.Icon),
                    UiX = uiX,
                    UiY = uiY
                });
            }
        }

        /// <summary>把世界坐标的路径换算到控件坐标系</summary>
        private void UpdatePath(double w, double h, double mapSize)
        {
            var path = PathPoints;
            if (path == null || path.Count < 2)
            {
                PathLine.Points = null;
                PathLine.Visibility = Visibility.Collapsed;
                return;
            }

            var points = new PointCollection(path.Count);
            foreach (var point in path)
            {
                points.Add(new Point(
                    (point.X / mapSize) * w,
                    (1.0 - (point.Y / mapSize)) * h));
            }

            PathLine.Points = points;
            PathLine.Visibility = Visibility.Visible;
        }

        /// <summary>以鼠标位置为锚点缩放；缩到 1x 时平移自动归零，地图恢复原始视角</summary>
        private void OnMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;

            double factor = e.Delta > 0 ? ZoomPerNotch : 1.0 / ZoomPerNotch;
            ZoomTo(_zoom * factor, e.GetPosition(this));
            e.Handled = true;
        }

        private void ZoomTo(double rawZoom, Point anchor)
        {
            double zoom = Math.Clamp(rawZoom, MinZoom, MaxZoom);

            // 反复放大缩小时浮点会留下 1.0000002 这种尾巴，贴边时直接归整，
            // 保证「缩到 1x」就是真正的原始视角
            if (zoom < MinZoom + 0.001) zoom = MinZoom;
            else if (zoom > MaxZoom - 0.001) zoom = MaxZoom;

            if (Math.Abs(zoom - _zoom) < 0.0001) return;

            double h = ActualHeight > 0 ? ActualHeight : FallbackSize;

            // 锚点在缩放前对应的地图坐标
            double contentX = (anchor.X - MapTranslate.X) / _zoom;
            double contentY = h + (anchor.Y - h - MapTranslate.Y) / _zoom;

            _zoom = zoom;
            MapScale.ScaleX = zoom;
            MapScale.ScaleY = zoom;
            PathLine.StrokeThickness = PathThickness / zoom;

            // 缩放后把同一个地图点挪回鼠标下方，再由 SetTranslate 做边界钳制
            SetTranslate(
                anchor.X - contentX * zoom,
                anchor.Y - h - (contentY - h) * zoom);

            ShowZoomBadge();
            ZoomChanged?.Invoke(_zoom);
        }

        /// <summary>滚轮缩放时立即显示倍率，不等悬停计时。</summary>
        private void ShowZoomBadge()
        {
            _zoomBadgeTimer.Stop();
            ShowZoomBadgeNow();
        }

        private void ShowZoomBadgeNow()
        {
            ZoomText.Text = FormatZoom(_zoom);
            ZoomBadge.Visibility = Visibility.Visible;
        }

        private void HideZoomBadge()
        {
            _zoomBadgeTimer.Stop();
            ZoomBadge.Visibility = Visibility.Collapsed;
        }

        /// <summary>倍率文案：1x 显示 ×1，其余最多两位小数。</summary>
        private static string FormatZoom(double zoom) => $"×{zoom:0.##}";

        private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _panning = true;
            _panStart = e.GetPosition(this);
            _panStartX = MapTranslate.X;
            _panStartY = MapTranslate.Y;
            Cursor = Cursors.SizeAll;
            CaptureMouse();
            e.Handled = true;
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_panning) return;

            Point now = e.GetPosition(this);
            SetTranslate(
                _panStartX + (now.X - _panStart.X),
                _panStartY + (now.Y - _panStart.Y));
        }

        private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_panning) return;

            EndPan();
            e.Handled = true;
        }

        private void EndPan()
        {
            _panning = false;
            Cursor = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        /// <summary>
        /// 平移的唯一入口：地图必须始终铺满整个边框，任何方向都不能拖出空白。
        /// 1x 时区间收成一个点 (0,0)，也就是边框左下角锁住地图左下角。
        /// </summary>
        private void SetTranslate(double x, double y)
        {
            double w = ActualWidth > 0 ? ActualWidth : FallbackSize;
            double h = ActualHeight > 0 ? ActualHeight : FallbackSize;

            MapTranslate.X = Math.Min(0.0, Math.Max(w * (1.0 - _zoom), x));
            MapTranslate.Y = Math.Min(h * (_zoom - 1.0), Math.Max(0.0, y));
        }

        /// <summary>回到 1x：倍率、平移、路径线宽全部复位</summary>
        private void ResetView()
        {
            _zoom = MinZoom;
            MapScale.ScaleX = 1.0;
            MapScale.ScaleY = 1.0;
            PathLine.StrokeThickness = PathThickness;
            MapTranslate.X = 0;
            MapTranslate.Y = 0;
            HideZoomBadge();
            ZoomChanged?.Invoke(_zoom);
        }
    }

    /// <summary>标点在画布上的展示副本（坐标已经换算成像素）</summary>
    public class WaypointDisplay : INotifyPropertyChanged
    {
        private bool _isSelected;

        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public ImageSource? IconImage { get; set; }
        public bool HasIconImage => IconImage != null;
        public double UiX { get; set; }
        public double UiY { get; set; }

        /// <summary>是否被列表选中：选中后地图标记放大并显示描边</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;

                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
