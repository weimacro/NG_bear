using NG_bear.core.Map;
using NG_bear.core.Overlay;
using NG_bear.ViewModels;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

using NG_bear.Views.Assets;

namespace NG_bear.Views.Hud
{
    /// <summary>雷达尺寸档位（主控制台切换，只改布局比例，不动方向 / 坐标逻辑）</summary>
    public enum RadarSizePreset
    {
        Small,
        Medium,
        Large,
    }

    /// <summary>雷达上的一个标点：UiX/UiY 是 400x400 雷达画布坐标（中心 200,200）</summary>
    public sealed class RadarWaypointItem
    {
        public double UiX { get; init; }
        public double UiY { get; init; }
        public string Name { get; init; } = "";
        public string IconText { get; init; } = "";
        public ImageSource? IconImage { get; init; }
        public bool HasIconImage => IconImage != null;
        /// <summary>超出雷达显示范围，已压在边缘（仅保留方向）</summary>
        public bool IsClamped { get; init; }
        public bool IsTracking { get; init; }
    }

    public partial class MapHudView : UserControl
    {
        private const string LayoutKey = "MapPanel";

        // 默认位置：右上角坐标文字下方，和坐标 ROI 左边界对齐（0.77）。
        // 圆形雷达比原来的矩形地图小一档，宽高都取 0.13（实际边长由 OverlayPanel 锁定为正方形）。
        public static readonly OverlayLayout DefaultLayout = new(0.77, 0.10, 0.13, 0.13);

        // 雷达画布固定 400x400，由 Viewbox 等比缩放；圆心与标记最大半径都按这个坐标系算
        private const double RadarCanvasSize = 400.0;
        private const double RadarCenter = RadarCanvasSize / 2.0;
        private const double RadarMarkerRadius = 174.0;

        // 雷达覆盖的世界范围（半径）。与原地图 2000 单位视口一致：
        // 只改显示方式，不改变任何世界坐标 / 方向的计算结果。
        private const double RadarRangeWorldUnits = 1000.0;

        private readonly ObservableCollection<RadarWaypointItem> _radarItems = new();

        private MapViewModel _viewModel;
        private readonly OverlayLayoutStore _layoutStore;
        private readonly WaypointService _waypointService;
        private double _currentAngle;

        // 追踪标记：由独立的标点 HUD 窗口设置，本控件只负责在雷达上高亮
        private Guid? _trackingWaypointId;

        // 雷达面板布局变化检测：比例没变就不重复通知外部窗口
        private double _lastLayoutLeft = double.NaN;
        private double _lastLayoutTop = double.NaN;
        private double _lastLayoutWidth = double.NaN;
        private double _lastLayoutHeight = double.NaN;

        /// <summary>用户在编辑模式里右键，请求退出编辑（由 HudManager 统一处理）</summary>
        public event Action? EditModeExitRequested;

        /// <summary>雷达面板位置 / 尺寸变化（拖动、缩放、切分辨率），标点 HUD 窗口据此重新贴靠</summary>
        public event Action? MapPanelLayoutChanged;

        public MapHudView(
            MapViewModel viewModel,
            OverlayLayoutStore layoutStore,
            WaypointService waypointService)
        {
            InitializeComponent();

            // 初始隐藏：拿到第一帧坐标后由 HudManager 显示
            Visibility = Visibility.Collapsed;

            _viewModel = viewModel;
            _layoutStore = layoutStore;
            _waypointService = waypointService;
            DataContext = viewModel;

            // HUD 可能在已经有坐标之后才创建：箭头先摆到当前朝向，避免第一次移动才转过去
            _currentAngle = viewModel.DisplayAngle;
            FacingArrowTransform.Angle = _currentAngle;

            RadarItems.ItemsSource = _radarItems;

            // 读上次保存的位置 / 尺寸；没有就用「坐标文字下方」的默认布局
            MapPanel.SetLayout(layoutStore.Get(LayoutKey, DefaultLayout));
            MapPanel.LayoutCommitted += layout => layoutStore.Save(LayoutKey, layout);

            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _waypointService.Changed += OnWaypointDataChanged;

            // HUD 可能在地图已经有坐标之后才创建（例如中途启动）：先补画一次
            RebuildRadar();

            // 雷达面板拖动 / 窗口尺寸变化后，通知独立的标点 HUD 重新贴到下方
            OverlayCanvas.LayoutUpdated += (_, _) => RaiseMapPanelLayoutChanged();
            MapPanel.SizeChanged += (_, _) => RaiseMapPanelLayoutChanged();

            // HUD 窗口停止时会销毁本控件，但 ViewModel / 服务是单例：
            // 不退订的话每次启动都会多挂一个处理器
            Unloaded += (s, e) =>
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _waypointService.Changed -= OnWaypointDataChanged;
            };
        }

        /// <summary>雷达面板宽度（DIP），标点 HUD 按它设宽度</summary>
        public double MapPanelWidth => MapPanel.ActualWidth;

        /// <summary>雷达面板在屏幕上的矩形（物理像素），标点 HUD 窗口按它定位</summary>
        public Rect GetMapPanelScreenRectPhysical()
        {
            if (!MapPanel.IsLoaded || MapPanel.ActualWidth <= 0 || MapPanel.ActualHeight <= 0)
                return Rect.Empty;

            Point origin = MapPanel.PointToScreen(new Point(0, 0));
            DpiScale dpi = VisualTreeHelper.GetDpi(MapPanel);

            return new Rect(
                origin.X,
                origin.Y,
                MapPanel.ActualWidth * dpi.DpiScaleX,
                MapPanel.ActualHeight * dpi.DpiScaleY);
        }

        /// <summary>
        /// 切换雷达数据源（多开：HUD 只有一个，DataContext 跟着前台实例走）。
        /// 换源时必须退订旧 ViewModel、复位箭头角度，否则会同时监听两个窗口的数据。
        /// </summary>
        public void AttachViewModel(MapViewModel viewModel)
        {
            if (ReferenceEquals(_viewModel, viewModel)) return;

            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = viewModel;
            DataContext = viewModel;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;

            // 新窗口的朝向与旧窗口无关：先停掉动画再把箭头摆到当前角度，
            // 否则会从上一个窗口的角度一路转过来
            FacingArrowTransform.BeginAnimation(RotateTransform.AngleProperty, null);
            _currentAngle = viewModel.DisplayAngle;
            FacingArrowTransform.Angle = _currentAngle;

            // 上一个窗口的追踪标记不属于新窗口
            _trackingWaypointId = null;
            RebuildRadar();
        }

        /// <summary>布局编辑：开启后雷达面板可拖动 / 缩放</summary>
        public void SetEditMode(bool enabled)
        {
            MapPanel.IsEditEnabled = enabled;
        }

        /// <summary>
        /// 切换雷达尺寸档位。只改布局比例，保持当前左上角位置；
        /// 位置太靠边时向左 / 向上收，保证正方形能完整放下。
        /// </summary>
        public void SetRadarSize(RadarSizePreset size)
        {
            double ratio = GetSizeRatio(size);

            OverlayLayout current = _layoutStore.Get(LayoutKey, DefaultLayout);
            double left = Math.Min(current.Left, Math.Max(0, 1 - ratio));
            double top = Math.Min(current.Top, Math.Max(0, 1 - ratio));

            var layout = new OverlayLayout(left, top, ratio, ratio).Clamp();
            MapPanel.SetLayout(layout);
            _layoutStore.Save(LayoutKey, layout);
        }

        /// <summary>档位对应的宽度比例（宽高一致，实际边长由 OverlayPanel 锁定）</summary>
        public static double GetSizeRatio(RadarSizePreset size) => size switch
        {
            RadarSizePreset.Small => 0.09,
            RadarSizePreset.Large => 0.18,
            _ => 0.13,
        };

        /// <summary>是否调整过布局（决定主界面「重置位置」按钮是否出现）</summary>
        public bool HasCustomLayout
            => _layoutStore.Get(LayoutKey, DefaultLayout) != DefaultLayout;

        /// <summary>恢复默认位置并写回布局文件</summary>
        public void ResetLayout()
        {
            MapPanel.SetLayout(DefaultLayout);
            _layoutStore.Save(LayoutKey, DefaultLayout);
        }

        /// <summary>设置 / 清除追踪标点（由标点 HUD 窗口调用）</summary>
        public void SetTrackingWaypoint(Guid? waypointId)
        {
            _trackingWaypointId = waypointId;
            RebuildRadar();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MapViewModel.FacingAngle) ||
                e.PropertyName == nameof(MapViewModel.CameraYaw))
            {
                AnimateArrow(_viewModel.DisplayAngle);
            }
            else if (e.PropertyName == nameof(MapViewModel.PlayerUiX))
            {
                RebuildRadar();
            }
        }

        /// <summary>
        /// 圆形雷达投影：固定北向（画布上方为北）。
        /// 直接使用世界坐标差（标点 - 玩家），不经过原来的视口换算，
        /// 因此不会修改 MapViewModel 里已有的坐标 / 方向计算结果。
        /// </summary>
        private void RebuildRadar()
        {
            _radarItems.Clear();

            if (!_viewModel.HasData) return;

            string world = _viewModel.WorldName;
            // 世界名偶尔识别为空：沿用上一帧的标点，避免雷达整块闪一下
            if (string.IsNullOrEmpty(world)) return;

            int playerX = _viewModel.PlayerX;
            int playerY = _viewModel.PlayerY;

            // 远的先画，近的压在上面，避免近处标点被远处的盖住
            foreach (Waypoint waypoint in _waypointService
                         .GetByOcrWorld(world, _viewModel.WorldNumber)
                         .OrderByDescending(w => WaypointDistance.SquaredTo(w.X, w.Y, playerX, playerY)))
            {
                double dx = waypoint.X - playerX;
                double dy = waypoint.Y - playerY;
                double distance = Math.Sqrt(dx * dx + dy * dy);

                double nx = distance < 0.001 ? 0 : dx / distance;
                double ny = distance < 0.001 ? 0 : dy / distance;

                // 超出范围的标点压在雷达边缘：只保留方向，不显示真实距离
                bool clamped = distance > RadarRangeWorldUnits;
                double radius = clamped
                    ? RadarMarkerRadius
                    : RadarMarkerRadius * (distance / RadarRangeWorldUnits);

                double uiX = RadarCenter + nx * radius;
                // 世界 Y 向上、画布 Y 向下，需要翻转
                double uiY = RadarCenter - ny * radius;

                bool isImage = WaypointIcons.IsImageIcon(waypoint.Icon);
                _radarItems.Add(new RadarWaypointItem
                {
                    UiX = uiX,
                    UiY = uiY,
                    Name = waypoint.Name,
                    IconText = isImage ? "" : waypoint.Icon,
                    IconImage = isImage ? WaypointIcons.LoadImage(waypoint.Icon) : null,
                    IsClamped = clamped,
                    IsTracking = _trackingWaypointId == waypoint.Id,
                });
            }
        }

        private void RaiseMapPanelLayoutChanged()
        {
            double left = Canvas.GetLeft(MapPanel);
            double top = Canvas.GetTop(MapPanel);
            double width = MapPanel.ActualWidth;
            double height = MapPanel.ActualHeight;

            if (left.Equals(_lastLayoutLeft)
                && top.Equals(_lastLayoutTop)
                && Math.Abs(width - _lastLayoutWidth) < 0.5
                && Math.Abs(height - _lastLayoutHeight) < 0.5)
            {
                return;
            }

            _lastLayoutLeft = left;
            _lastLayoutTop = top;
            _lastLayoutWidth = width;
            _lastLayoutHeight = height;

            MapPanelLayoutChanged?.Invoke();
        }

        private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 只有编辑模式才会走到这里（平时整块不参与命中测试）
            if (!MapPanel.IsEditEnabled) return;

            e.Handled = true;
            ShowEditMenu();
        }

        /// <summary>编辑模式右键菜单：完成保存 / 取消恢复进入编辑前的布局</summary>
        private void ShowEditMenu()
        {
            var menu = new ContextMenu
            {
                PlacementTarget = this,
                Placement = PlacementMode.MousePoint
            };

            var complete = new MenuItem { Header = "完成布局调整" };
            complete.Click += (_, _) =>
            {
                menu.IsOpen = false;
                EditModeExitRequested?.Invoke();
            };

            menu.Items.Add(complete);
            menu.IsOpen = true;
        }

        private void AnimateArrow(double targetAngle)
        {
            // 计算最短路径，防止跨 360 度时绕大圈
            double delta = targetAngle - _currentAngle;
            while (delta > 180) delta -= 360;
            while (delta < -180) delta += 360;

            // 角度变化很小时不重启动画，避免原地抖动
            if (Math.Abs(delta) < 0.5) return;

            double newAngle = _currentAngle + delta;

            var anim = new DoubleAnimation
            {
                To = newAngle,
                Duration = TimeSpan.FromMilliseconds(90),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };

            FacingArrowTransform.BeginAnimation(RotateTransform.AngleProperty, anim);
            _currentAngle = newAngle;
        }

        /// <summary>外部改 JSON / 主界面删除标点：重画雷达，追踪目标没了就清掉高亮</summary>
        private void OnWaypointDataChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_trackingWaypointId is Guid id &&
                    _waypointService.GetAll().All(w => w.Id != id))
                {
                    _trackingWaypointId = null;
                }

                RebuildRadar();
            }));
        }
    }
}
