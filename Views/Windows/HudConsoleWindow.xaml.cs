using NG_bear.core.Window;
using NG_bear.Views.Hud;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NG_bear.Views.Windows
{
    /// <summary>控制台里可以单独开关的 HUD 区块</summary>
    public enum HudConsoleSection
    {
        Account,
        Log,
        Map
    }

    /// <summary>
    /// HUD 控制台：铺满游戏客户区的独立顶层窗口，按 F6 唤出 / 收起。
    ///
    /// 整窗铺满客户区并把背景压暗 30%，面板占 70% 居中；
    /// 因此点击面板外的暗色区域仍落在控制台窗口上，不会把鼠标交回游戏。
    /// 打开时关闭鼠标穿透并激活窗口，收起时恢复 WS_EX_NOACTIVATE。
    /// </summary>
    public partial class HudConsoleWindow : Window
    {
        // F6：游戏按键图里未绑定，和标点 HUD 的 Alt+V 一样用轮询而不是 RegisterHotKey
        private const int Vk_F6 = 0x75;
        private const int VkEscape = 0x1B;
        private const int VkTab = 0x09;

        // 可放行的系统快捷键按键（Alt / Ctrl / Shift / Win / 菜单键，以及 Alt+Tab 的 Tab）
        private const int VkShift = 0x10;
        private const int VkControl = 0x11;
        private const int VkMenu = 0x12;
        private const int VkLShift = 0xA0;
        private const int VkRShift = 0xA1;
        private const int VkLControl = 0xA2;
        private const int VkRControl = 0xA3;
        private const int VkLMenu = 0xA4;
        private const int VkRMenu = 0xA5;
        private const int VkLWin = 0x5B;
        private const int VkRWin = 0x5C;

        private const int HotkeyPollMs = 100;

        // 低层键盘钩子：控制台打开期间拦截游戏按键
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        // 控制台面板占游戏客户区的比例（宽、高都是 70%）
        private const double PanelRatio = 0.7;

        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardHookData
        {
            public int VkCode;
            public int ScanCode;
            public int Flags;
            public int Time;
            public IntPtr ExtraInfo;
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(
            int idHook, LowLevelKeyboardProc callback, IntPtr module, uint threadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(
            IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetModuleHandle(string? moduleName);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint point);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        private readonly IWindowManager _windowManager;
        private readonly Func<IntPtr> _trackedHwnd;

        private DispatcherTimer? _hotkeyTimer;
        private bool _keyDown;
        private bool _escapeDown;

        private IntPtr _keyboardHook;
        private LowLevelKeyboardProc? _keyboardProc;

        // 钩子吞掉 F6 抬起后异步键状态可能还残留「按下」，
        // 卸载后先忽略一次「按下」，等看到抬起再恢复正常轮询
        private bool _ignoreHotkeyUntilRelease;

        private bool _visible;

        private int _lastPlacementX = int.MinValue;
        private int _lastPlacementY = int.MinValue;
        private int _lastPlacementWidth = int.MinValue;
        private int _lastPlacementHeight = int.MinValue;

        /// <summary>F6 是否允许响应（游戏在前台，或前台是本程序 HUD）</summary>
        public Func<bool>? CanHandleHotkey { get; set; }

        /// <summary>用户点了某个 HUD 开关</summary>
        public event Action<HudConsoleSection, bool>? SectionEnabledChanged;

        /// <summary>用户切换雷达尺寸档位</summary>
        public event Action<RadarSizePreset>? RadarSizeRequested;

        /// <summary>用户点了「调整布局 / 完成调整」</summary>
        public event Action? LayoutEditRequested;

        /// <summary>
        /// 每次打开前拉一次当前状态（账号 / 日志 / 地图 / 编辑态 / 雷达尺寸），
        /// 避免关着控制台时通过右键结束编辑后，再打开按钮文案还是旧的。
        /// </summary>
        public Func<(bool Account, bool Log, bool Map, bool EditMode, RadarSizePreset RadarSize)>? StateProvider { get; set; }

        public HudConsoleWindow(IWindowManager windowManager, Func<IntPtr> trackedHwnd)
        {
            InitializeComponent();

            _windowManager = windowManager;
            _trackedHwnd = trackedHwnd;

            // 窗口尺寸由 Win32 SetWindowPos 驱动，WPF 的 Width/Height 不会自动跟着变；
            // 这里同步窗口属性，并按实际尺寸重算 70% 面板
            SizeChanged += (_, _) =>
            {
                if (ActualWidth > 0) Width = ActualWidth;
                if (ActualHeight > 0) Height = ActualHeight;

                UpdatePanelSize();
            };

            // 钩子装不上时的兜底：ESC 仍然能关控制台
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape) return;

                e.Handled = true;
                HideAnimated();
            };

            StartHotkeyWatcher();
        }

        /// <summary>当前是否处于打开状态（Overlay 层面；动画中仍算打开）</summary>
        public bool IsOpen => _visible;

        /// <summary>
        /// 首次显示前先 Show 一次拿到 HWND，撑满客户区后再隐藏。
        /// 句柄必须先存在，HudManager 才能设置工具窗口样式并登记前台豁免。
        /// </summary>
        public void InitializeHidden()
        {
            // 控制台里没有输入框，不需要输入法；被激活后不让 IME 拦按键
            InputMethod.SetIsInputMethodEnabled(this, false);

            if (!IsVisible) Show();
            UpdateLayout();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetNoActivate(hwnd, true);
                _windowManager.SetClickThrough(hwnd, true);
            }

            UpdatePlacement();
            UpdatePanelSize();
            HideImmediate();
        }

        /// <summary>同步开关状态（HUD 重新创建 / 外部改变编辑态时调用，不会触发 Click）</summary>
        public void SyncState(
            bool account, bool log, bool map, bool editMode,
            RadarSizePreset radarSize)
        {
            AccountHudToggle.IsChecked = account;
            LogHudToggle.IsChecked = log;
            MapHudToggle.IsChecked = map;
            SetRadarSizeState(radarSize);
            SetEditModeState(editMode);
        }

        /// <summary>打开 / 恢复前刷新 UI 状态，确保和 HudManager 的真实状态一致</summary>
        private void RefreshStateFromProvider()
        {
            var state = StateProvider?.Invoke();
            if (state == null) return;

            SyncState(
                state.Value.Account, state.Value.Log, state.Value.Map,
                state.Value.EditMode, state.Value.RadarSize);
        }

        /// <summary>雷达尺寸档位按钮的选中态</summary>
        public void SetRadarSizeState(RadarSizePreset size)
        {
            RadarSmallButton.Tag = size == RadarSizePreset.Small ? "active" : null;
            RadarMediumButton.Tag = size == RadarSizePreset.Medium ? "active" : null;
            RadarLargeButton.Tag = size == RadarSizePreset.Large ? "active" : null;
        }

        /// <summary>布局编辑态变化：按钮文案和提示跟着换</summary>
        public void SetEditModeState(bool enabled)
        {
            LayoutEditButton.Content = enabled ? "完成调整" : "调整布局";
            LayoutHint.Text = enabled
                ? "编辑中：拖动 / 缩放面板，右键完成"
                : "可调整日志、雷达与日志入口图标的位置 / 大小";
        }

        /// <summary>按窗口实际尺寸把面板撑到 70%</summary>
        private void UpdatePanelSize()
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;

            PanelRoot.Width = ActualWidth * PanelRatio;
            PanelRoot.Height = ActualHeight * PanelRatio;
        }

        /// <summary>
        /// 铺满游戏客户区。整窗都参与命中测试，点击面板外的暗色背景
        /// 也不会穿透回游戏。
        /// </summary>
        public void UpdatePlacement()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            IntPtr gameHwnd = _trackedHwnd();
            if (gameHwnd == IntPtr.Zero) return;

            var client = _windowManager.GetClientScreenRect(gameHwnd);
            if (client.Width <= 0 || client.Height <= 0) return;

            if (client.X == _lastPlacementX
                && client.Y == _lastPlacementY
                && client.Width == _lastPlacementWidth
                && client.Height == _lastPlacementHeight)
            {
                return;
            }

            _lastPlacementX = client.X;
            _lastPlacementY = client.Y;
            _lastPlacementWidth = client.Width;
            _lastPlacementHeight = client.Height;

            SetWindowPos(hwnd, IntPtr.Zero,
                client.X, client.Y, client.Width, client.Height,
                SwpNoZOrder | SwpNoActivate);
        }

        /// <summary>
        /// 从其他窗口返回游戏时按切换前的快照恢复：
        /// 显示但不抢前台（用户刚切回游戏，键盘焦点必须留在游戏上）。
        /// </summary>
        public void RestoreOpen()
        {
            if (_visible) return;

            RefreshStateFromProvider();

            _visible = true;

            if (!IsVisible) Show();
            UpdateLayout();
            UpdatePlacement();
            UpdatePanelSize();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetClickThrough(hwnd, false);
                _windowManager.SetNoActivate(hwnd, false);
            }

            InstallKeyboardHook();

            // 切窗口回来时控制权仍归控制台：不把前台还给游戏
            ActivateForInteraction();

            BeginAnimation(OpacityProperty,
                new DoubleAnimation(Opacity, 1, TimeSpan.FromMilliseconds(140)));
        }

        /// <summary>立即收起（切窗口 / 停止辅助时用，不播动画）</summary>
        public void HideImmediate()
        {
            _visible = false;
            UninstallKeyboardHook();

            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            if (IsVisible) Hide();

            RestoreNoActivate();
        }

        // ===== F6 =====

        private void StartHotkeyWatcher()
        {
            if (_hotkeyTimer != null) return;

            _hotkeyTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(HotkeyPollMs)
            };
            _hotkeyTimer.Tick += (_, _) => PollHotkey();
            _hotkeyTimer.Start();
        }

        private void StopHotkeyWatcher()
        {
            if (_hotkeyTimer == null) return;

            _hotkeyTimer.Stop();
            _hotkeyTimer = null;
        }

        private void PollHotkey()
        {
            // 钩子装着（控制台打开中）时 F6 完全交给钩子处理，轮询不读键状态。
            // 否则钩子吞掉 F6 抬起后 GetAsyncKeyState 可能仍报「按下」，
            // 轮询会把同一次按键再判一遍 → 刚打开的控制台又立刻被切回去
            if (_keyboardHook != IntPtr.Zero) return;

            bool down = (GetAsyncKeyState(Vk_F6) & 0x8000) != 0;

            if (_ignoreHotkeyUntilRelease)
            {
                if (!down)
                {
                    _ignoreHotkeyUntilRelease = false;
                    _keyDown = false;
                }
                return;
            }

            bool pressed = down && !_keyDown;
            _keyDown = down;

            if (!pressed) return;
            if (CanHandleHotkey?.Invoke() == false) return;

            Toggle();
        }

        private void Toggle()
        {
            if (_visible) HideAnimated();
            else OpenWindow();
        }

        // ===== 键盘拦截 =====

        /// <summary>
        /// 控制台打开期间安装低层键盘钩子：
        /// 前台是控制台或游戏时，除 ESC / F6 和系统快捷键外的按键全部吞掉，
        /// 游戏不会收到 ESC、WASD 等输入。控制台收起后立即卸载。
        /// </summary>
        private void InstallKeyboardHook()
        {
            if (_keyboardHook != IntPtr.Zero) return;

            _keyboardProc ??= KeyboardHookProc;
            _keyboardHook = SetWindowsHookEx(
                WH_KEYBOARD_LL, _keyboardProc, GetModuleHandle(null), 0);
        }

        private void UninstallKeyboardHook()
        {
            if (_keyboardHook == IntPtr.Zero) return;

            IntPtr hook = _keyboardHook;
            _keyboardHook = IntPtr.Zero;

            // 卸载时钩子可能还没收到 ESC 抬起（窗口已经隐了），
            // 不清掉的话下次打开后的第一次 ESC 会被当成「长按重复」而失效
            _escapeDown = false;

            // 关闭控制台的那次 F6 抬起被钩子吞了，异步键状态可能还没复位：
            // 先等一次抬起，避免轮询把这次按键再当成「新按下」重新打开
            _ignoreHotkeyUntilRelease = true;

            UnhookWindowsHookEx(hook);
        }

        private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
                return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

            int message = (int)wParam;
            if (message != WM_KEYDOWN && message != WM_KEYUP
                && message != WM_SYSKEYDOWN && message != WM_SYSKEYUP)
            {
                return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }

            int vk = Marshal.PtrToStructure<KeyboardHookData>(lParam).VkCode;

            // 只拦「前台是控制台」或「前台是游戏」两种情况，其它程序正常用键盘
            IntPtr self = new WindowInteropHelper(this).Handle;
            IntPtr game = _trackedHwnd();
            IntPtr foreground = GetForegroundWindow();

            bool target = foreground == self
                || (game != IntPtr.Zero && foreground == game);

            if (!target)
                return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

            bool down = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;

            // ESC：关控制台，并吞掉按下 / 抬起 / 长按重复，游戏收不到这次 ESC
            if (vk == VkEscape)
            {
                if (down && !_escapeDown)
                {
                    _escapeDown = true;
                    Dispatcher.BeginInvoke(new Action(HideAnimated));
                }
                else if (!down)
                {
                    _escapeDown = false;
                }

                return (IntPtr)1;
            }

            // F6：这里直接处理，避免和轮询触发两次；同时同步轮询边沿状态
            if (vk == Vk_F6)
            {
                if (down && !_keyDown)
                {
                    _keyDown = true;
                    Dispatcher.BeginInvoke(new Action(Toggle));
                }
                else if (!down)
                {
                    _keyDown = false;
                }

                return (IntPtr)1;
            }

            // 放行系统快捷键（Alt、Ctrl、Shift、Win、菜单键、Alt+Tab），避免把用户困住
            if (IsSystemKey(vk))
                return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

            return (IntPtr)1;
        }

        private static bool IsSystemKey(int vk)
        {
            switch (vk)
            {
                case VkShift:
                case VkControl:
                case VkMenu:
                case VkLShift:
                case VkRShift:
                case VkLControl:
                case VkRControl:
                case VkLMenu:
                case VkRMenu:
                case VkLWin:
                case VkRWin:
                    return true;
                case VkTab:
                    // Alt+Tab 切窗口
                    return (GetAsyncKeyState(VkMenu) & 0x8000) != 0;
                default:
                    return false;
            }
        }

        // ===== 导航 / 操作 =====

        private void OnNavFeaturesClick(object sender, RoutedEventArgs e)
            => ShowPage(NavFeaturesButton, PageFeatures);

        private void OnNavScriptsClick(object sender, RoutedEventArgs e)
            => ShowPage(NavScriptsButton, PageScripts);

        private void OnNavSettingsClick(object sender, RoutedEventArgs e)
            => ShowPage(NavSettingsButton, PageSettings);

        /// <summary>切换导航页：只切换可见性，页面内容互不影响</summary>
        private void ShowPage(Button activeButton, Grid activePage)
        {
            foreach (Button button in new[] { NavFeaturesButton, NavScriptsButton, NavSettingsButton })
                button.Tag = button == activeButton ? "active" : null;

            PageFeatures.Visibility = PageFeatures == activePage ? Visibility.Visible : Visibility.Collapsed;
            PageScripts.Visibility = PageScripts == activePage ? Visibility.Visible : Visibility.Collapsed;
            PageSettings.Visibility = PageSettings == activePage ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnAccountHudClick(object sender, RoutedEventArgs e)
            => SectionEnabledChanged?.Invoke(HudConsoleSection.Account, AccountHudToggle.IsChecked == true);

        private void OnLogHudClick(object sender, RoutedEventArgs e)
            => SectionEnabledChanged?.Invoke(HudConsoleSection.Log, LogHudToggle.IsChecked == true);

        private void OnMapHudClick(object sender, RoutedEventArgs e)
            => SectionEnabledChanged?.Invoke(HudConsoleSection.Map, MapHudToggle.IsChecked == true);

        private void OnRadarSizeClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button) return;

            // 用控件名映射档位：Tag 已经被用来表示选中态（active），不能再承载尺寸值
            RadarSizePreset size = button.Name switch
            {
                nameof(RadarSmallButton) => RadarSizePreset.Small,
                nameof(RadarMediumButton) => RadarSizePreset.Medium,
                nameof(RadarLargeButton) => RadarSizePreset.Large,
                _ => RadarSizePreset.Medium,
            };

            SetRadarSizeState(size);
            RadarSizeRequested?.Invoke(size);
        }

        private void OnLayoutEditClick(object sender, RoutedEventArgs e)
            => LayoutEditRequested?.Invoke();

        private void OnCloseClick(object sender, RoutedEventArgs e)
            => HideAnimated();

        // ===== 显隐 =====

        private void OpenWindow()
        {
            RefreshStateFromProvider();

            _visible = true;
            InstallKeyboardHook();

            if (!IsVisible) Show();
            UpdateLayout();
            UpdatePlacement();
            UpdatePanelSize();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                // 打开后要能直接点：关掉穿透、允许激活
                _windowManager.SetClickThrough(hwnd, false);
                _windowManager.SetNoActivate(hwnd, false);
            }

            ActivateForInteraction();

            BeginAnimation(OpacityProperty,
                new DoubleAnimation(Opacity, 1, TimeSpan.FromMilliseconds(140)));
        }

        private void HideAnimated()
        {
            if (!_visible)
            {
                HideImmediate();
                return;
            }

            _visible = false;

            var close = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(120));
            close.Completed += (_, _) =>
            {
                if (_visible) return;   // 收起过程中又被 F6 打开

                BeginAnimation(OpacityProperty, null);
                Opacity = 0;
                if (IsVisible) Hide();
                RestoreNoActivate();
                UninstallKeyboardHook();
            };

            BeginAnimation(OpacityProperty, close);
        }

        /// <summary>激活窗口，并把鼠标移进控制台面板，保证开关和按钮立即可点</summary>
        private void ActivateForInteraction()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            _windowManager.SetNoActivate(hwnd, false);
            Activate();

            if (GetForegroundWindow() != hwnd)
            {
                IntPtr foreground = GetForegroundWindow();
                uint foregroundThread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
                uint currentThread = GetCurrentThreadId();
                bool attached = false;

                if (foregroundThread != 0 && foregroundThread != currentThread)
                    attached = AttachThreadInput(currentThread, foregroundThread, true);

                SetForegroundWindow(hwnd);

                if (attached)
                    AttachThreadInput(currentThread, foregroundThread, false);
            }

            Focus();
            MoveCursorIntoPanel();
        }

        /// <summary>鼠标不在面板上时移到面板中心；已经在面板里就不动</summary>
        private void MoveCursorIntoPanel()
        {
            UpdateLayout();

            if (PanelRoot.ActualWidth <= 0 || PanelRoot.ActualHeight <= 0) return;

            Point topLeft = PanelRoot.PointToScreen(new Point(0, 0));
            Point bottomRight = PanelRoot.PointToScreen(
                new Point(PanelRoot.ActualWidth, PanelRoot.ActualHeight));

            if (GetCursorPos(out NativePoint cursor))
            {
                bool inside = cursor.X >= topLeft.X && cursor.X <= bottomRight.X
                           && cursor.Y >= topLeft.Y && cursor.Y <= bottomRight.Y;
                if (inside) return;
            }

            SetCursorPos(
                (int)((topLeft.X + bottomRight.X) / 2),
                (int)((topLeft.Y + bottomRight.Y) / 2));
        }

        private void RestoreNoActivate()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                _windowManager.SetNoActivate(hwnd, true);
        }

        protected override void OnClosed(EventArgs e)
        {
            StopHotkeyWatcher();
            UninstallKeyboardHook();
            base.OnClosed(e);
        }
    }
}
