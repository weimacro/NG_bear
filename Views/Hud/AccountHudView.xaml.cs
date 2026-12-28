using NG_bear.core;
using NG_bear.ViewModels;
using NG_bear.core.Window;

using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NG_bear.Views.Hud
{
    /// <summary>
    /// 账号 HUD（UserControl）：按钮贴在游戏用户名输入框右端，点击后在输入框正下方展开账号列表。
    /// 它是 UnifiedHudWindow 根 Canvas 上的一个子元素，尺寸被撑满整个游戏客户区，
    /// 内部按钮 / 面板按「输入框相对客户区的坐标」绝对定位，拖动游戏窗口时内部无需重排。
    ///
    /// 列表只读：每行一个「切换账号」按钮；编辑 / 删除 / 添加全部收敛到主窗口「账号管理」页，
    /// HUD 内不再创建弹窗，也不再维护确认遮罩。
    /// 展开 / 收起只对面板做「拉窗帘」裁剪动画（自上而下揭开，收起时反向收回）。
    /// </summary>
    public partial class AccountHudView : UserControl
    {
        // ===== 布局比例（相对游戏客户区，换分辨率时视觉一致）=====
        private const double AnchorOffsetXRatio = 0.018;   // 按钮相对匹配图像右上角向左收的比例
        private const double AnchorOffsetYRatio = 0.009;   // 按钮相对匹配图像顶部向下偏的比例
        private const double PanelWidthRatio = 0.15;      // 面板宽度 = 客户区宽度的 15%
        private const double PanelMinWidth = 180;         // 面板最小宽度，避免小窗口压得过窄

        // ===== 固定尺寸（DIP）=====
        private const double ButtonSize = 26;         // 按钮固定尺寸
        private const double PanelGap = 5;            // 面板顶部贴合按钮底部
        private const double PanelPadding = 8;        // 与 HudAccountPanelBorder 的 Padding 一致
        private const double PanelBorderThickness = 1;// 与 HudAccountPanelBorder 的 BorderThickness 一致
        private const double ItemSlotHeight = 46;     // 条目 44 + 上下 margin 各 1
        private const int MinRows = 2;                // 最少按两行算，面板不会太扁
        private const int MaxRows = 5;                // 超过五行改为滚动
        private const int PanelRevealDurationMs = 180; // 面板「拉窗帘」动画时长

        private readonly HudViewModel _viewModel;
        private readonly IWindowManager _windowManager;

        // ===== 锚点：匹配图像在「游戏客户区坐标系」下的矩形（物理像素）=====
        private System.Drawing.Rectangle _inputRect = System.Drawing.Rectangle.Empty;
        private double _buttonCenterX;  // 橙色按钮中心（整块 HUD 淡入淡出的缩放原点）
        private double _buttonCenterY;
        private double _panelLeft;
        private double _panelTop;
        private double _panelWidth;
        private double _panelHeight;

        // 展开态：面板可见；折叠态：只显示输入框右端的按钮
        private bool _expanded;

        // 面板「拉窗帘」：只改裁剪矩形的高度（顶部对齐），面板本身不动透明度 / 缩放。
        // 展开 = 从上往下揭开；收起 = 反向收回（高度从满变 0）
        private readonly RectangleGeometry _panelClip = new RectangleGeometry();
        private bool _panelAnimating;   // 裁剪动画是否正在播
        private int _panelAnimVersion;  // 动画代次：快速来回点击时用来作废旧动画的收尾

        /// <summary>整块 HUD 的显示 / 收起动画（作用在内部画布上，显隐作用在本控件上）</summary>
        public HudTransition Transition { get; }

        public AccountHudView(HudViewModel viewModel, IWindowManager windowManager)
        {
            InitializeComponent();

            // 初始隐藏：由 HudManager 按登录态 / 前台状态决定何时显示
            Visibility = Visibility.Collapsed;

            // 需要能接收键盘（Esc 收起面板）
            Focusable = true;

            // 客户区尺寸变了要重排：偏移和面板宽度都是按比例算的，
            // 整块 HUD 动画的缩放原点也要按新画布重新归一化
            SizeChanged += (s, e) =>
            {
                ApplyLayout();
                UpdateCanvasTransformOrigin();
            };

            // 面板展开 / 收起用「拉窗帘」：裁剪矩形始终顶部对齐，只改高度。
            // 初始高度为 0 = 完全收起，展开时由 AnimatePanel 从 0 拉到全高
            AccountPanel.Clip = _panelClip;
            _panelClip.Rect = new Rect(0, 0, 0, 0);

            _viewModel = viewModel;
            _windowManager = windowManager;
            DataContext = viewModel;

            // 动画作用在画布上（按钮和面板一起进出），Visibility 收在本控件上
            Transition = new HudTransition(OverlayCanvas, this);

            // 账号增删（来自账号管理页）会改变面板高度
            _viewModel.Accounts.CollectionChanged += OnAccountsChanged;

            // 点击 HUD 内面板以外的地方时收起
            Root.PreviewMouseLeftButtonDown += OnRootPreviewMouseLeftButtonDown;

            // 被隐藏（切窗口 / 离开登录界面）时恢复折叠态；下次显示时永远从按钮开始
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) ResetToCollapsed();
            };

            Unloaded += (s, e) =>
            {
                _viewModel.Accounts.CollectionChanged -= OnAccountsChanged;
            };
        }

        /// <summary>
        /// 统一窗口失去激活（用户点到游戏 / 桌面 / 别的程序）时由 UnifiedHudWindow 转发。
        /// 直接收回成按钮，不用装全局鼠标钩子。
        /// </summary>
        public void NotifyWindowDeactivated()
        {
            if (_expanded) Collapse(returnFocus: false);
        }

        /// <summary>统一窗口的 HWND（设置 NOACTIVATE / 激活都要用它）</summary>
        private IntPtr HudHwnd
            => Window.GetWindow(this) is { } window
                ? new WindowInteropHelper(window).Handle
                : IntPtr.Zero;

        // ===== 锚点 / 画布布局 =====

        /// <summary>
        /// 由 HudManager 传入用户名输入框在「游戏客户区坐标系」下的矩形（物理像素）。
        ///
        /// 窗口铺满整个游戏客户区，窗口左上角就是客户区左上角 (0,0)，
        /// 所以内部控件全部按这个相对坐标摆放，不再需要算屏幕坐标、也不用移动窗口本身。
        /// 拖动游戏窗口时相对坐标根本不变，这里会直接返回、一次 WPF 写入都不做。
        /// </summary>
        public void SetAnchor(System.Drawing.Rectangle inputClientRect)
        {
            if (inputClientRect.Width <= 0 || inputClientRect.Height <= 0) return;
            if (_inputRect == inputClientRect) return;

            _inputRect = inputClientRect;
            ApplyLayout();
        }

        /// <summary>
        /// 按匹配图像的位置摆放按钮 / 面板。
        /// 按钮锚在匹配图像右上角（向左收、向下偏），面板固定比例宽度，在按钮正下方展开。
        /// 折叠与展开共用同一套内部坐标，按钮在展开 / 收起时不会跳动。
        /// </summary>
        private void ApplyLayout()
        {
            if (_inputRect.Width <= 0 || _inputRect.Height <= 0) return;

            // 锚点是物理像素，Canvas 坐标是 DIP：缩放显示器上必须换算
            var dpi = VisualTreeHelper.GetDpi(this);

            double anchorLeft = _inputRect.Left / dpi.DpiScaleX;
            double anchorTop = _inputRect.Top / dpi.DpiScaleY;
            double anchorWidth = _inputRect.Width / dpi.DpiScaleX;
            double anchorHeight = _inputRect.Height / dpi.DpiScaleY;

            // 画布即游戏客户区，所有偏移与面板尺寸都按它的比例算
            double canvasWidth = OverlayCanvas.ActualWidth;
            double canvasHeight = OverlayCanvas.ActualHeight > 0
                ? OverlayCanvas.ActualHeight
                : anchorTop + anchorHeight;

            // 按钮锚在匹配图像右上角，按客户区比例向左收、向下偏
            double buttonLeft = anchorLeft + anchorWidth - canvasWidth * AnchorOffsetXRatio;
            double buttonTop = anchorTop + canvasHeight * AnchorOffsetYRatio;

            AccountToggleButton.Width = ButtonSize;
            AccountToggleButton.Height = ButtonSize;
            Canvas.SetLeft(AccountToggleButton, buttonLeft);
            Canvas.SetTop(AccountToggleButton, buttonTop);

            // 整块 HUD 淡入 / 淡出的缩放原点跟着橙色按钮走：
            // 画布铺满客户区，用画布中心会让按钮在动画里朝屏幕中间飞
            _buttonCenterX = buttonLeft + ButtonSize / 2;
            _buttonCenterY = buttonTop + ButtonSize / 2;
            UpdateCanvasTransformOrigin();

            // 面板宽度按客户区比例取，过于窄的窗口用最小宽度兜底
            _panelWidth = canvasWidth > 0
                ? Math.Max(PanelMinWidth, canvasWidth * PanelWidthRatio)
                : PanelMinWidth;
            _panelHeight = ComputePanelHeight();

            // 面板在按钮正下方：右边缘与按钮右边缘对齐，面板向左展开，顶部紧贴按钮下沿
            double buttonRight = buttonLeft + ButtonSize;
            _panelLeft = canvasWidth > 0
                ? Math.Clamp(
                    buttonRight - _panelWidth,
                    0,
                    Math.Max(0, canvasWidth - _panelWidth))
                : buttonRight - _panelWidth;
            _panelTop = buttonTop + ButtonSize + PanelGap;

            Canvas.SetLeft(AccountPanel, _panelLeft);
            Canvas.SetTop(AccountPanel, _panelTop);
            AccountPanel.Width = _panelWidth;
            AccountPanel.Height = _panelHeight;

            // 面板尺寸变了：裁剪矩形（拉窗帘的窗口）跟着同步，避免揭开时露出一条空白
            SyncPanelClip();
        }

        /// <summary>
        /// 整块 HUD 动画的缩放原点（归一化到画布尺寸）。
        /// 客户区缩放后 ActualWidth/Height 才会变，所以尺寸变化时也要重算。
        /// </summary>
        private void UpdateCanvasTransformOrigin()
        {
            double canvasWidth = OverlayCanvas.ActualWidth;
            double canvasHeight = OverlayCanvas.ActualHeight;
            if (canvasWidth <= 0 || canvasHeight <= 0) return;

            OverlayCanvas.RenderTransformOrigin = new Point(
                _buttonCenterX / canvasWidth,
                _buttonCenterY / canvasHeight);
        }

        /// <summary>面板高度按账号数量算（最少两行，超过五行滚动）</summary>
        private double ComputePanelHeight()
        {
            int count = _viewModel.Accounts.Count;
            int rows = Math.Clamp(count <= 0 ? MinRows : count, MinRows, MaxRows);

            // 边框厚度也要算进去：Border 的 1px 上下边框会吃掉内容高度，
            // 少算这 2px 时两行列表会刚好被挤出滚动条
            return PanelBorderThickness * 2 + PanelPadding * 2 + rows * ItemSlotHeight;
        }

        private void OnAccountsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_expanded) ApplyLayout();
        }

        // ===== 展开 / 收起 =====

        private void OnAccountToggleClick(object sender, RoutedEventArgs e)
        {
            if (_expanded) Collapse(returnFocus: true);
            else Expand();
        }

        private void Expand()
        {
            if (_expanded) return;

            _expanded = true;

            // 只摆内部元素，窗口尺寸和位置由 HudManager 用 Win32 驱动
            ApplyLayout();

            // 面板自上而下「拉窗帘」揭开
            AnimatePanel(show: true);

            // 激活统一窗口：这样点到游戏时能收到 Deactivated，把面板收回按钮
            var hwnd = HudHwnd;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetNoActivate(hwnd, false);
                _windowManager.Activate(hwnd);
            }
        }

        /// <summary>
        /// 面板「拉窗帘」：裁剪矩形宽度固定为面板宽、顶部对齐，只动高度。
        ///   show = true  从上往下揭开（高度 0 → 全高）
        ///   show = false 反向收回（高度 全高 → 0），播完才真正隐藏面板
        /// 快速来回点击时从当前裁剪高度接续，不会跳变。
        /// </summary>
        private void AnimatePanel(bool show)
        {
            double width = _panelWidth;
            double height = _panelHeight;

            // 上一段动画还没播完（连续点击）：从当前裁开的高度接着往下 / 往回播。
            // 否则一开始就显式取端点：展开从 0 开始，收起从全高开始
            double fromHeight = _panelAnimating ? _panelClip.Rect.Height : (show ? 0 : height);

            _panelClip.BeginAnimation(RectangleGeometry.RectProperty, null);
            _panelClip.Rect = new Rect(0, 0, width, fromHeight);

            AccountPanel.Visibility = Visibility.Visible;
            // 收回期间面板还看得见但不能响应点击，避免收起瞬间又被点中
            AccountPanel.IsHitTestVisible = show;

            var duration = new Duration(TimeSpan.FromMilliseconds(PanelRevealDurationMs));
            // 反向播放：揭开用 EaseOut（先快后慢），收回用 EaseIn（先慢后快）
            var ease = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };

            var reveal = new RectAnimation(
                new Rect(0, 0, width, fromHeight),
                new Rect(0, 0, width, show ? height : 0),
                duration)
            {
                EasingFunction = ease
            };

            int version = ++_panelAnimVersion;
            _panelAnimating = true;

            reveal.Completed += (s, e) =>
            {
                // 期间又点了按钮：本次动画已被新动画取代，收尾交给新动画
                if (version != _panelAnimVersion) return;

                _panelAnimating = false;

                _panelClip.BeginAnimation(RectangleGeometry.RectProperty, null);
                _panelClip.Rect = new Rect(0, 0, width, show ? height : 0);

                if (!show)
                    AccountPanel.Visibility = Visibility.Collapsed;
            };

            _panelClip.BeginAnimation(RectangleGeometry.RectProperty, reveal);
        }

        /// <summary>
        /// 面板尺寸变化（账号增删 / 输入框缩放）后同步裁剪矩形：
        /// 展开态 = 全尺寸（等于没有裁剪），折叠态 = 高度 0。
        /// 动画期间不动，交给动画自己收尾。
        /// </summary>
        private void SyncPanelClip()
        {
            if (_panelAnimating) return;

            _panelClip.BeginAnimation(RectangleGeometry.RectProperty, null);
            _panelClip.Rect = new Rect(0, 0, _panelWidth, _expanded ? _panelHeight : 0);
        }

        /// <summary>被隐藏时把面板动画清干净，下次展开从「高度 0」重新拉开</summary>
        private void ResetPanelAnimation()
        {
            _panelAnimVersion++;   // 作废还在跑的那段动画的收尾
            _panelAnimating = false;

            _panelClip.BeginAnimation(RectangleGeometry.RectProperty, null);
            _panelClip.Rect = new Rect(0, 0, _panelWidth, 0);

            AccountPanel.IsHitTestVisible = true;
            AccountPanel.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// 收回成按钮。returnFocus=true 时把键盘焦点还给游戏（Esc / 再点按钮收起用），
        /// 失活引起的收起（用户已经点到别处）不需要再抢回前台。
        /// </summary>
        private void Collapse(bool returnFocus)
        {
            if (!_expanded) return;

            _expanded = false;
            // 面板反向拉窗帘收回（高度全高 → 0），动画结束才真正隐藏
            AnimatePanel(show: false);
            ApplyLayout();

            // 先把前台交还游戏，再恢复 NOACTIVATE。
            // 只有确认前台真的回到游戏才恢复：如果抢前台失败，HUD 仍是活动窗口，
            // 这时给它加 NOACTIVATE 会被系统摘掉活动态，前台短暂变成空，
            // HudManager 判定「切走了」把整个 HUD 收掉，看起来就是闪一下
            bool canRestoreNoActivate = true;
            if (returnFocus)
            {
                var gameHwnd = _windowManager.FindWindow(GameProfile.ProcessName);
                if (gameHwnd != IntPtr.Zero)
                    _windowManager.ForceFocusToWindow(gameHwnd);

                canRestoreNoActivate = gameHwnd == IntPtr.Zero
                    || _windowManager.IsForeground(gameHwnd);
            }

            if (canRestoreNoActivate)
            {
                var hwnd = HudHwnd;
                if (hwnd != IntPtr.Zero)
                    _windowManager.SetNoActivate(hwnd, true);
            }
        }

        /// <summary>被隐藏时的复位：不激活任何窗口，只把界面状态清干净</summary>
        private void ResetToCollapsed()
        {
            _expanded = false;
            ResetPanelAnimation();
            ApplyLayout();

            var hwnd = HudHwnd;
            if (hwnd != IntPtr.Zero)
                _windowManager.SetNoActivate(hwnd, true);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _expanded)
            {
                Collapse(returnFocus: true);
                e.Handled = true;
                return;
            }

            base.OnKeyDown(e);
        }

        private void OnRootPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_expanded) return;

            // 点面板 / 按钮以外的地方也收起，和「点 HUD 以外即收起」保持一致
            var source = e.OriginalSource as DependencyObject;
            if (IsInside(source, AccountPanel) || IsInside(source, AccountToggleButton))
                return;

            Collapse(returnFocus: false);
        }

        // ===== 切换账号 =====

        // 行内「切换」按钮：点一下直接切号
        private void OnItemSwitchClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is AccountViewModel vm)
                SwitchToAccount(vm);
            e.Handled = true;
        }

        /// <summary>
        /// 切换账号：切换一开始就收起成按钮并把焦点还给游戏，
        /// AccountSwitcher 会自己再确认一次前台，这里先还回去能少等一次切换。
        /// </summary>
        private void SwitchToAccount(AccountViewModel vm)
        {
            if (!vm.SwitchCommand.CanExecute(null)) return;

            // 点哪一行就选中哪一行，列表状态和实际登录的账号保持一致
            _viewModel.SelectAccount(vm);
            AccountList.SelectedItem = vm;

            Collapse(returnFocus: true);
            vm.SwitchCommand.Execute(null);
        }

        private static bool IsInside(DependencyObject? source, DependencyObject container)
        {
            while (source != null)
            {
                if (ReferenceEquals(source, container)) return true;
                source = VisualTreeHelper.GetParent(source);
            }
            return false;
        }
    }
}
