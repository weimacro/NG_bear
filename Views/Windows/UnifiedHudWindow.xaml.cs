
using NG_bear.core.Logging;
using NG_bear.core.Overlay;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using NG_bear.Views.Hud;

namespace NG_bear.Views.Windows
{
    /// <summary>
    /// 唯一的全屏透明 HUD 窗口（统一平台）。
    /// 账号 HUD、日志悬浮层、地图 HUD 都是根 Canvas 上的 UserControl 子元素，
    /// 尺寸 = 游戏客户区、位置 = 客户区左上角，由 HudManager 用 Win32 驱动。
    ///
    /// 主 HUD 是唯一的容器：它一隐藏（Opacity = 0），下面挂的所有 HUD 一起消失。
    /// 标点 HUD 是独立窗口（整个窗口统一整窗穿透，无法对第三方游戏做分区命中），
    /// 但显隐完全由 HudManager 统一控制，行为上跟随主 HUD。
    ///
    /// 后添加的子元素在上层，所以先加日志、再加地图、最后加账号：
    /// 账号按钮 / 面板始终压在最上面。
    /// </summary>
    public partial class UnifiedHudWindow : Window
    {
        /// <summary>账号 HUD（按钮 + 账号列表面板）</summary>
        public AccountHudView AccountHud { get; }

        /// <summary>日志悬浮层</summary>
        public LogHudView LogHud { get; }

        /// <summary>地图 HUD（可拖动 / 缩放，默认在坐标文字下方）</summary>
        public MapHudView MapHud { get; }

        /// <summary>顶部功能运行提示 HUD（默认在主 HUD 顶部居中）</summary>
        public NotificationHudView NotificationHud { get; }

        /// <summary>用户在编辑提示条上右键，请求退出编辑模式</summary>
        public event Action? EditExitRequested;

        public UnifiedHudWindow(
            HudViewModel viewModel,
            MapViewModel mapViewModel,
            IWindowManager windowManager,
            ILogService logService,
            OverlayLayoutStore layoutStore,
            NG_bear.core.Map.WaypointService waypointService,
            NG_bear.core.Hud.NotificationService notificationService)
        {
            InitializeComponent();

            LogHud = new LogHudView(logService, layoutStore);
            MapHud = new MapHudView(mapViewModel, layoutStore, waypointService);
            AccountHud = new AccountHudView(viewModel, windowManager);
            NotificationHud = new NotificationHudView(notificationService);

            // Canvas 子元素不会自动拉伸，这里按画布尺寸手动铺满。
            // 后添加的在上层：提示 HUD 放在账号之后，压在所有业务 HUD 之上；
            // 编辑提示条在 XAML 里声明且 ZIndex=600，仍保持最上层。
            HudCanvas.Children.Add(LogHud);
            HudCanvas.Children.Add(MapHud);
            HudCanvas.Children.Add(AccountHud);
            HudCanvas.Children.Add(NotificationHud);

            HudCanvas.SizeChanged += (_, _) => SyncChildSizes();
            SyncChildSizes();

            // 提示条宽度由文字决定，居中位置要等它完成布局后才知道
            EditModeHint.SizeChanged += (_, _) => CenterEditHint();

            // 窗口尺寸由 HudManager 用 Win32 撑满客户区，WPF 的 Width/Height 属性不会自己跟着变。
            // 不同步的话，依赖 Window 尺寸的布局计算会一直按初始的 1280x720 来算
            SizeChanged += (_, _) =>
            {
                if (ActualWidth > 0) Width = ActualWidth;
                if (ActualHeight > 0) Height = ActualHeight;
            };

            // 用户点到游戏 / 桌面 / 别的程序时收回账号面板（不用装全局鼠标钩子）
            Deactivated += (_, _) => AccountHud.NotifyWindowDeactivated();
        }

        /// <summary>把各个 UserControl 撑满画布（窗口被 ResizeWindow 改变尺寸后调用）</summary>
        private void SyncChildSizes()
        {
            double width = HudCanvas.ActualWidth;
            double height = HudCanvas.ActualHeight;
            if (width <= 0 || height <= 0) return;

            LogHud.Width = width;
            LogHud.Height = height;
            AccountHud.Width = width;
            AccountHud.Height = height;

            // 地图 HUD 也铺满画布，真正的面板由内部 OverlayPanel 按保存的比例摆放；
            // 这样拖动 / 缩放 / 换分辨率都由 OverlayPanel 自己处理，不再写死右下角
            MapHud.Width = width;
            MapHud.Height = height;

            // 提示 HUD 不拉伸：宽度随文字自适应，只需在新画布尺寸下重新顶部居中
            NotificationHud.Center();

            CenterEditHint();
        }

        /// <summary>布局编辑提示条：只在编辑模式显示</summary>
        public void SetEditHintVisible(bool visible)
        {
            EditModeHint.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

            if (visible)
                CenterEditHint();
        }

        /// <summary>提示条水平居中（Canvas 子元素不会自动居中）</summary>
        private void CenterEditHint()
        {
            double canvasWidth = HudCanvas.ActualWidth;
            double hintWidth = EditModeHint.ActualWidth;
            if (canvasWidth <= 0 || hintWidth <= 0) return;

            Canvas.SetLeft(EditModeHint, (canvasWidth - hintWidth) / 2);
        }

        private void OnEditHintRightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            EditExitRequested?.Invoke();
        }
    }
}
