using NG_bear.core.Map;
using NG_bear.core.Overlay;
using NG_bear.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

using NG_bear.Views.Assets;

namespace NG_bear.Views.Hud
{
    public partial class MapHudView : UserControl
    {
        private const string LayoutKey = "MapPanel";

        // 默认位置：右上角坐标文字下方，和坐标 ROI 左边界对齐（0.77），
        // 宽度/高度按 400x400 地图在 1904x1067 客户区下的比例。
        private static readonly OverlayLayout DefaultLayout = new(0.77, 0.10, 0.21, 0.375);

        private MapViewModel _viewModel;
        private readonly OverlayLayoutStore _layoutStore;
        private readonly WaypointService _waypointService;
        private double _currentAngle;

        // 当前生效的地图底图对应的世界名（世界名偶尔识别为空时沿用，避免底图闪烁）
        private string _backgroundWorldName = "";

        // 追踪标记：由独立的标点 HUD 窗口设置，本控件只负责把它画在地图上
        private Guid? _trackingWaypointId;

        // 地图面板布局变化检测：比例没变就不重复通知外部窗口
        private double _lastLayoutLeft = double.NaN;
        private double _lastLayoutTop = double.NaN;
        private double _lastLayoutWidth = double.NaN;
        private double _lastLayoutHeight = double.NaN;

        // ===== 最近标点预览（地图面板下方，只展示不响应鼠标）=====
        private const int PreviewShowMs = 10000;
        private const int PreviewOpenMs = 500;
        private const int PreviewCloseMs = 220;
        private const int PreviewGap = 6;
        private const int PreviewCount = 4;

        private DispatcherTimer? _previewTimer;
        private int _previewAnimVersion;
        private string _lastPreviewWorld = "";

        /// <summary>用户在编辑模式里右键，请求退出编辑（由 HudManager 统一处理）</summary>
        public event Action? EditModeExitRequested;

        /// <summary>地图面板位置 / 尺寸变化（拖动、缩放、切分辨率），标点 HUD 窗口据此重新贴靠</summary>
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

            // 读上次保存的位置 / 尺寸；没有就用「坐标文字下方」的默认布局
            MapPanel.SetLayout(layoutStore.Get(LayoutKey, DefaultLayout));
            MapPanel.LayoutCommitted += layout => layoutStore.Save(LayoutKey, layout);

            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _waypointService.Changed += OnWaypointDataChanged;
            UpdateMapBackground();

            // 地图面板拖动 / 窗口尺寸变化后，通知独立的标点 HUD 重新贴到下方
            OverlayCanvas.LayoutUpdated += (_, _) => RaiseMapPanelLayoutChanged();
            MapPanel.SizeChanged += (_, _) => RaiseMapPanelLayoutChanged();

            // HUD 窗口停止时会销毁本控件，但 ViewModel / 服务是单例：
            // 不退订的话每次启动都会多挂一个处理器
            Unloaded += (s, e) =>
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _waypointService.Changed -= OnWaypointDataChanged;
                _previewTimer?.Stop();
                _previewTimer = null;
            };
        }

        /// <summary>地图面板宽度（DIP），标点 HUD 窗口按它设宽度</summary>
        public double MapPanelWidth => MapPanel.ActualWidth;

        /// <summary>地图面板在屏幕上的矩形（物理像素），标点 HUD 窗口按它定位</summary>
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
        /// 切换地图数据源（多开：HUD 只有一个，DataContext 跟着前台实例走）。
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
            _currentAngle = viewModel.FacingAngle;
            FacingArrowTransform.Angle = _currentAngle;

            // 上一个窗口的底图和追踪标记不属于新窗口
            _backgroundWorldName = "";
            _trackingWaypointId = null;
            TrackingMarker.Visibility = Visibility.Collapsed;
            UpdateMapBackground();

            // 换源后新窗口还没坐标，旧窗口的最近标点预览作废
            ResetWaypointPreview();
        }

        /// <summary>布局编辑：开启后地图面板可拖动 / 缩放</summary>
        public void SetEditMode(bool enabled)
        {
            MapPanel.IsEditEnabled = enabled;
        }

        /// <summary>设置 / 清除追踪标点（由标点 HUD 窗口调用）</summary>
        public void SetTrackingWaypoint(Guid? waypointId)
        {
            _trackingWaypointId = waypointId;
            UpdateTrackingMarker();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MapViewModel.FacingAngle))
                AnimateArrow(_viewModel.FacingAngle);
            else if (e.PropertyName == nameof(MapViewModel.WorldName))
            {
                UpdateMapBackground();
                UpdateWaypointPreview();
            }
            else if (e.PropertyName == nameof(MapViewModel.PlayerUiX))
            {
                UpdateMapBackgroundLayout();
                UpdateTrackingMarker();
            }
        }

        /// <summary>地图 HUD 底图：图片画在 400x400 画布上，跟着 Viewbox 一起缩放</summary>
        private void UpdateMapBackground()
        {
            // 世界名偶尔会有一帧识别为空，沿用上一张底图，避免闪烁
            if (!string.IsNullOrEmpty(_viewModel.WorldName))
                _backgroundWorldName = _viewModel.WorldName;

            var image = string.IsNullOrEmpty(_backgroundWorldName)
                ? null
                : MapBackgrounds.Load(_backgroundWorldName);

            MapBackground.Source = image;
            MapBackground.Visibility = image != null ? Visibility.Visible : Visibility.Collapsed;
            MapGridLayer.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;

            UpdateMapBackgroundLayout();
        }

        /// <summary>
        /// 底图覆盖的是整张世界地图（0..MapSize），这里按当前视口裁剪：
        /// 只显示 ViewportLeft/Top 起、ViewSize 大小的那一块，而不是把整张图缩进画布。
        /// </summary>
        private void UpdateMapBackgroundLayout()
        {
            double worldSize = _viewModel.MapSize;
            double viewSize = _viewModel.ViewSize;
            if (worldSize <= 0 || viewSize <= 0)
                return;

            // 世界 → 画布的换算比例：400 像素代表 viewSize 个世界单位
            double scale = 400.0 / viewSize;
            double display = worldSize * scale;

            MapBackground.Width = display;
            MapBackground.Height = display;

            Canvas.SetLeft(MapBackground, -_viewModel.ViewportLeftX * scale);

            // 图片顶部对应世界最大 Y；游戏 Y 向上，画布 Y 向下，需要翻转
            Canvas.SetTop(MapBackground, 400.0 - (worldSize - _viewModel.ViewportTopY) * scale);
        }

        // ===== 最近标点预览 =====

        /// <summary>
        /// 进入非主世界时在地图面板下方弹出最近的几个标点（含距离），10 秒后收起。
        /// 同一个世界只弹一次；回主世界清空记录，下次再进还会弹。
        /// </summary>
        private void UpdateWaypointPreview()
        {
            string world = _viewModel.WorldName;
            if (string.IsNullOrEmpty(world)) return;   // 识别偶尔空一帧，沿用当前预览

            if (world == MapWorlds.MainWorldName)
            {
                _lastPreviewWorld = "";
                HideWaypointPreview();
                return;
            }

            if (world == _lastPreviewWorld) return;
            _lastPreviewWorld = world;

            if (!RebuildWaypointPreview(world)) return;

            PositionWaypointPreview();
            ShowWaypointPreview();
        }

        /// <summary>按当前玩家坐标取最近的 4 个标点；没有标点时返回 false</summary>
        private bool RebuildWaypointPreview(string world)
        {
            int playerX = _viewModel.PlayerX;
            int playerY = _viewModel.PlayerY;

            IEnumerable<Waypoint> candidates = _waypointService.GetByWorld(world, _viewModel.WorldNumber);

            // 编号对不上时退化为该世界全部标点（和地图上的标点同一套规则）
            if (!candidates.Any() && world != MapWorlds.MainWorldName)
                candidates = _waypointService.GetAll().Where(w => w.WorldName == world);

            var rows = candidates
                .OrderBy(w => WaypointDistance.SquaredTo(w.X, w.Y, playerX, playerY))
                .Take(PreviewCount)
                .Select(w =>
                {
                    bool isImage = WaypointIcons.IsImageIcon(w.Icon);
                    return new WaypointHudItem
                    {
                        WaypointId = w.Id,
                        X = w.X,
                        Y = w.Y,
                        Name = w.Name,
                        IconText = isImage ? "" : w.Icon,
                        IconImage = isImage ? WaypointIcons.LoadImage(w.Icon) : null,
                        Distance = WaypointDistance.Format(w.X, w.Y, playerX, playerY)
                    };
                })
                .ToList();

            WaypointPreviewTitle.Text = $"{world} · 附近标点";
            WaypointPreviewList.ItemsSource = rows;
            return rows.Count > 0;
        }

        private void ShowWaypointPreview()
        {
            _previewTimer?.Stop();
            _previewTimer = null;

            // 版本号 +1：上一次收起的 Completed 不再生效
            _previewAnimVersion++;
            WaypointPreview.Visibility = Visibility.Visible;

            WaypointPreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            WaypointPreviewScale.ScaleY = 0;

            var open = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(PreviewOpenMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            WaypointPreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, open);

            _previewTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(PreviewShowMs)
            };
            _previewTimer.Tick += (_, _) => HideWaypointPreview();
            _previewTimer.Start();
        }

        /// <summary>收起预览（标点 HUD 唤出 / 回主世界 / 换地图数据源时调用）</summary>
        public void HideWaypointPreview()
        {
            _previewTimer?.Stop();
            _previewTimer = null;

            if (WaypointPreview.Visibility != Visibility.Visible) return;

            int version = ++_previewAnimVersion;
            var close = new DoubleAnimation(
                WaypointPreviewScale.ScaleY, 0, TimeSpan.FromMilliseconds(PreviewCloseMs));

            close.Completed += (_, _) =>
            {
                // 收起途中又被重新弹出：这次 Completed 作废
                if (version != _previewAnimVersion) return;

                WaypointPreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                WaypointPreviewScale.ScaleY = 0;
                WaypointPreview.Visibility = Visibility.Collapsed;
            };

            WaypointPreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, close);
        }

        /// <summary>立即清掉预览（换地图数据源时用，不要动画）</summary>
        private void ResetWaypointPreview()
        {
            _previewTimer?.Stop();
            _previewTimer = null;
            _previewAnimVersion++;
            _lastPreviewWorld = "";

            WaypointPreviewScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            WaypointPreviewScale.ScaleY = 0;
            WaypointPreview.Visibility = Visibility.Collapsed;
            WaypointPreviewList.ItemsSource = null;
        }

        /// <summary>预览和地图面板左对齐、贴在其正下方，宽度跟面板一致</summary>
        private void PositionWaypointPreview()
        {
            double left = Canvas.GetLeft(MapPanel);
            double top = Canvas.GetTop(MapPanel);
            if (double.IsNaN(left) || double.IsNaN(top)) return;

            Canvas.SetLeft(WaypointPreview, left);
            Canvas.SetTop(WaypointPreview, top + MapPanel.ActualHeight + PreviewGap);
            WaypointPreview.Width = Math.Max(MapPanel.ActualWidth, 1);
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

            PositionWaypointPreview();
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

            var cancel = new MenuItem { Header = "取消本次调整" };
            cancel.Click += (_, _) =>
            {
                menu.IsOpen = false;

                // 恢复进入编辑时的快照，并同步写回布局文件
                var snapshot = MapPanel.EditStartLayout;
                MapPanel.RevertToEditStart();
                _layoutStore.Save(LayoutKey, snapshot);

                EditModeExitRequested?.Invoke();
            };

            menu.Items.Add(complete);
            menu.Items.Add(cancel);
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

        /// <summary>追踪中的标点：在视野内画在真实位置，出视野就贴到画布边缘</summary>
        private void UpdateTrackingMarker()
        {
            if (_trackingWaypointId is not Guid id)
            {
                TrackingMarker.Visibility = Visibility.Collapsed;
                return;
            }

            Waypoint? waypoint = _waypointService.GetAll().FirstOrDefault(w => w.Id == id);
            if (waypoint == null)
            {
                _trackingWaypointId = null;
                TrackingMarker.Visibility = Visibility.Collapsed;
                return;
            }

            double scale = 400.0 / Math.Max(_viewModel.ViewSize, 1);
            double uiX = (waypoint.X - _viewModel.ViewportLeftX) * scale;
            double uiY = 400.0 - (waypoint.Y - _viewModel.ViewportTopY) * scale;

            bool isImage = WaypointIcons.IsImageIcon(waypoint.Icon);
            TrackingIconText.Text = isImage ? "" : waypoint.Icon;
            TrackingIconText.Visibility = isImage ? Visibility.Collapsed : Visibility.Visible;
            TrackingIconImage.Source = isImage ? WaypointIcons.LoadImage(waypoint.Icon) : null;
            TrackingIconImage.Visibility = isImage ? Visibility.Visible : Visibility.Collapsed;
            TrackingName.Text = waypoint.Name;

            const double margin = 18;
            double clampedX = Math.Clamp(uiX, margin, 400 - margin);
            double clampedY = Math.Clamp(uiY, margin, 400 - margin);

            Canvas.SetLeft(TrackingMarker, clampedX - TrackingMarker.Width / 2);
            Canvas.SetTop(TrackingMarker, clampedY - 12);
            TrackingMarker.Visibility = Visibility.Visible;
        }

        /// <summary>外部改 JSON / 主界面删除标点：追踪目标没了就清掉标记</summary>
        private void OnWaypointDataChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 预览开着时标点被增删改：重新算最近的 4 个
                if (WaypointPreview.Visibility == Visibility.Visible && _lastPreviewWorld.Length > 0)
                    RebuildWaypointPreview(_lastPreviewWorld);

                if (_trackingWaypointId is not Guid id) return;
                if (_waypointService.GetAll().Any(w => w.Id == id)) return;

                _trackingWaypointId = null;
                TrackingMarker.Visibility = Visibility.Collapsed;
            }));
        }
    }
}
