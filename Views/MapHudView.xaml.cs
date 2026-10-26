using NG_bear.core.Overlay;
using NG_bear.ViewModels;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NG_bear.Views
{
    public partial class MapHudView : UserControl
    {
        private const string LayoutKey = "MapPanel";

        // 默认位置：右上角坐标文字下方，和坐标 ROI 左边界对齐（0.77），
        // 宽度/高度按 400x400 地图在 1904x1067 客户区下的比例。
        private static readonly OverlayLayout DefaultLayout = new(0.77, 0.10, 0.21, 0.375);

        private readonly MapViewModel _viewModel;
        private readonly OverlayLayoutStore _layoutStore;
        private double _currentAngle;

        /// <summary>用户在编辑模式里右键，请求退出编辑（由 HudManager 统一处理）</summary>
        public event Action? EditModeExitRequested;

        public MapHudView(MapViewModel viewModel, OverlayLayoutStore layoutStore)
        {
            InitializeComponent();

            // 初始隐藏：拿到第一帧坐标后由 HudManager 显示
            Visibility = Visibility.Collapsed;

            _viewModel = viewModel;
            _layoutStore = layoutStore;
            DataContext = viewModel;

            // 读上次保存的位置 / 尺寸；没有就用「坐标文字下方」的默认布局
            MapPanel.SetLayout(layoutStore.Get(LayoutKey, DefaultLayout));
            MapPanel.LayoutCommitted += layout => layoutStore.Save(LayoutKey, layout);

            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            // HUD 窗口停止时会销毁本控件，但 ViewModel 是单例：
            // 不退订的话每次启动都会多挂一个处理器
            Unloaded += (s, e) => _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        /// <summary>布局编辑：开启后地图面板可拖动 / 缩放</summary>
        public void SetEditMode(bool enabled)
        {
            MapPanel.IsEditEnabled = enabled;
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MapViewModel.FacingAngle))
                AnimateArrow(_viewModel.FacingAngle);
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
    }
}
