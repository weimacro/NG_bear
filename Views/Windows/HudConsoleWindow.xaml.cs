using NG_bear.core.Fishing;
using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Platform;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using NG_bear.Views.Hud;
using Cv2 = OpenCvSharp.Cv2;
using Mat = OpenCvSharp.Mat;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using static NG_bear.core.Platform.NativeMethods;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;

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
        // 控制台热键（默认 F6）：游戏按键图里未绑定，和标点 HUD 一样用轮询而不是 RegisterHotKey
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

        // 控制台面板占游戏客户区的比例（宽、高都是 70%）
        private const double PanelRatio = 0.7;

        private readonly IWindowManager _windowManager;
        private readonly Func<IntPtr> _trackedHwnd;
        private readonly HotkeyService _hotkeyService;
        private readonly ILogService? _logService;
        private IDisposable? _f6Hotkey;
        private IDisposable? _f12Hotkey;
        private bool _closed;

        private bool _keyDown;
        private bool _escapeDown;

        private IntPtr _keyboardHook;
        private LowLevelKeyboardProc? _keyboardProc;

        // 钩子诊断：安装次数 / 回调次数 / 本次安装时间，只写「控制台」细节日志
        private int _hookInstallCount;
        private int _hookCallbackCount;
        private DateTime? _hookInstalledAt;

        private bool _visible;

        private FishingController? _fishing;

        /// <summary>钓鱼托管器：由 HudConsoleCoordinator 注入，功能页用它启停并显示实时阶段。</summary>
        public FishingController? Fishing
        {
            get => _fishing;
            set
            {
                if (ReferenceEquals(_fishing, value)) return;

                if (_fishing != null)
                    _fishing.StatusChanged -= OnFishingStatusChanged;

                _fishing = value;

                if (_fishing != null)
                    _fishing.StatusChanged += OnFishingStatusChanged;

                UpdateFishingStatus();
            }
        }

        private ScriptEditorViewModel? _scripts;
        private bool _syncScriptPicker;

        /// <summary>
        /// 脚本：由 HudConsoleCoordinator 注入。控制台只做选择 / 启停 / 状态显示，
        /// 块的增删改仍然在主窗口「脚本」页完成。
        /// </summary>
        public ScriptEditorViewModel? Scripts
        {
            get => _scripts;
            set
            {
                if (ReferenceEquals(_scripts, value)) return;

                if (_scripts != null)
                    _scripts.RunnerStateChanged -= OnScriptStateChanged;

                _scripts = value;

                if (_scripts != null)
                {
                    _scripts.RunnerStateChanged += OnScriptStateChanged;
                    _scripts.Reload();
                }

                _syncScriptPicker = true;
                ScriptPicker.ItemsSource = _scripts?.Scripts;
                ScriptPicker.SelectedItem = _scripts?.Selected;
                _syncScriptPicker = false;

                UpdateScriptStatus();
            }
        }

        private int _lastPlacementX = int.MinValue;        private int _lastPlacementY = int.MinValue;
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

        public HudConsoleWindow(IWindowManager windowManager, HotkeyService hotkeyService,
            Func<IntPtr> trackedHwnd, ILogService? logService = null)
        {
            InitializeComponent();

            _windowManager = windowManager;
            _hotkeyService = hotkeyService;
            _trackedHwnd = trackedHwnd;
            _logService = logService;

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

            // HUD 控制台 / 停止任务热键来自 HotkeySettings，用户修改后立即重新注册
            RegisterHotkeys();
            HotkeySettings.Changed += OnHotkeySettingsChanged;

            UpdateFishingStatus();
        }

        /// <summary>当前 HUD 控制台热键（取组合键的最后一个主键，供键盘钩子使用）</summary>
        private static int HudConsoleVk => HotkeySettings.Get(HotkeyAction.HudConsole).Last();

        private void RegisterHotkeys()
        {
            // 配置变更通过 Dispatcher.BeginInvoke 投递，窗口关闭后才执行时不能再注册
            if (_closed) return;

            _f6Hotkey?.Dispose();
            _f12Hotkey?.Dispose();

            // 控制台打开期间钩子也会处理该热键并调用 SuppressUntilRelease 防止双触发
            _f6Hotkey = _hotkeyService.Register(
                HotkeySettings.Get(HotkeyAction.HudConsole),
                OnHotkeyPressed,
                () => CanHandleHotkey?.Invoke() != false);

            // 停止任务：任务运行期间才响应
            _f12Hotkey = _hotkeyService.Register(
                HotkeySettings.Get(HotkeyAction.StopTask),
                OnStopHotkey,
                () => _fishing?.IsRunning == true || _scripts?.IsRunning == true);
        }

        private void OnHotkeySettingsChanged()
        {
            Dispatcher.BeginInvoke(new Action(RegisterHotkeys));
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
                : "可调整日志与雷达的位置 / 大小";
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
                SWP_NOZORDER | SWP_NOACTIVATE);
        }

        /// <summary>
        /// 从其他窗口返回游戏时按切换前的快照恢复：
        /// 显示但不抢前台（用户刚切回游戏，键盘焦点必须留在游戏上）。
        /// </summary>
        public void RestoreOpen()
        {
            if (_visible) return;

            RefreshStateFromProvider();
            UpdateFishingStatus();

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

        /// <summary>
        /// F6 按下（HotkeyService 在 UI 线程轮询）。控制台打开期间 F6 由低层键盘钩子处理，
        /// 轮询这条路径直接跳过，避免同一次按键触发两次。
        /// </summary>
        private void OnHotkeyPressed()
        {
            if (_keyboardHook != IntPtr.Zero) return;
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
            IntPtr module = GetModuleHandle(null);
            _keyboardHook = SetWindowsHookEx(
                WH_KEYBOARD_LL, _keyboardProc, module, 0);

            if (_keyboardHook == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                _logService?.Error("控制台",
                    $"键盘钩子安装失败：SetWindowsHookEx(WH_KEYBOARD_LL) 返回 NULL，"
                    + $"Win32 错误码 {error}（{new Win32Exception(error).Message}），"
                    + $"hMod=0x{module.ToInt64():X}，安装线程 {Environment.CurrentManagedThreadId}；"
                    + "本次控制台打开期间按键拦截不可用（F6 / ESC 仍可关闭控制台），热键轮询本身不受影响");
                return;
            }

            _hookInstallCount++;
            _hookInstalledAt = DateTime.Now;
            _logService?.Detail("控制台",
                $"键盘钩子已安装：handle=0x{_keyboardHook.ToInt64():X}，hMod=0x{module.ToInt64():X}，"
                + $"线程 {Environment.CurrentManagedThreadId}，第 {_hookInstallCount} 次");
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
            _hotkeyService.SuppressUntilRelease(HudConsoleVk);

            bool uninstalled = UnhookWindowsHookEx(hook);
            int error = uninstalled ? 0 : Marshal.GetLastWin32Error();

            string alive = _hookInstalledAt is { } installedAt
                ? $"{(DateTime.Now - installedAt).TotalMilliseconds:F0} ms"
                : "未知";
            _hookInstalledAt = null;

            if (uninstalled)
            {
                _logService?.Detail("控制台",
                    $"键盘钩子已卸载：handle=0x{hook.ToInt64():X}，存活 {alive}，"
                    + $"累计回调 {_hookCallbackCount} 次；下次打开控制台会重新安装");
            }
            else
            {
                _logService?.Warning("控制台",
                    $"键盘钩子卸载失败：UnhookWindowsHookEx(0x{hook.ToInt64():X}) 返回 false，"
                    + $"Win32 错误码 {error}（{new Win32Exception(error).Message}）；"
                    + "句柄已丢弃，下次打开控制台会重新安装");
            }
        }

        private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            _hookCallbackCount++;

            if (_hookCallbackCount == 1)
            {
                _logService?.Detail("控制台", "键盘钩子回调已触发（钩子确实生效）");
            }
            else if (_hookCallbackCount % 500 == 0)
            {
                _logService?.Detail("控制台", $"键盘钩子回调累计 {_hookCallbackCount} 次");
            }

            try
            {
                long startedAt = Stopwatch.GetTimestamp();
                IntPtr result = HandleKeyboardHook(nCode, wParam, lParam);
                double elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

                // 低级钩子回调必须尽快返回，超过系统 LowLevelHooksTimeout 会被跳过；
                // 这里只有几次窗口消息比较，出现大数值说明 UI 线程被其它逻辑拖住
                if (elapsedMs > 100)
                {
                    _logService?.Warning("控制台",
                        $"键盘钩子回调耗时 {elapsedMs:F1} ms，接近 / 超过系统钩子超时阈值，可能被系统跳过");
                }

                return result;
            }
            catch (Exception ex)
            {
                // 托管异常绝不能逃出原生回调；放行按键，避免整个键盘输入被卡住
                _logService?.Error("控制台",
                    $"键盘钩子回调异常（已放行）：{ex.GetType().Name}: {ex.Message}");
                return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }
        }

        private IntPtr HandleKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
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

            // 控制台热键：这里直接处理，避免和轮询触发两次；同时同步轮询边沿状态
            if (vk == HudConsoleVk)
            {
                if (down && !_keyDown)
                {
                    _keyDown = true;
                    // 这次 F6 由钩子处理：告诉轮询跳过，避免同一次按键再触发一次
                    _hotkeyService.SuppressUntilRelease(HudConsoleVk);
                    Dispatcher.BeginInvoke(new Action(Toggle));
                }
                else if (!down)
                {
                    _keyDown = false;
                }

                return (IntPtr)1;
            }

            // 焦点在次数输入框时把按键交还 WPF，否则数字会被下面的默认吞键拦掉
            if (FishingCountBox.IsKeyboardFocusWithin)
                return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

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

        /// <summary>切换导航页：只切换可见性，页面内容互不影响</summary>
        private void ShowPage(Button activeButton, Grid activePage)
        {
            foreach (Button button in new[] { NavFeaturesButton, NavScriptsButton })
                button.Tag = button == activeButton ? "active" : null;

            PageFeatures.Visibility = PageFeatures == activePage ? Visibility.Visible : Visibility.Collapsed;
            PageScripts.Visibility = PageScripts == activePage ? Visibility.Visible : Visibility.Collapsed;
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

        /// <summary>
        /// 开始钓鱼：识别要求游戏在前台（FrameHub 只在前台产帧），
        /// 所以先收起控制台、把前台交还游戏，再启动单轮托管。
        /// </summary>
        private void OnFishingToggleClick(object sender, RoutedEventArgs e)
            => ToggleFishing(autoCast: true);

        /// <summary>手动抛竿：由玩家在游戏内抛竿，程序检测进入钓鱼模式后负责上钩与收杆。</summary>
        private void OnFishingManualClick(object sender, RoutedEventArgs e)
            => ToggleFishing(autoCast: false);

        private void ToggleFishing(bool autoCast)
        {
            if (Fishing == null) return;

            if (Fishing.IsRunning)
            {
                Fishing.Stop();
                UpdateFishingStatus();
                return;
            }

            int count = 1;
            if (autoCast && int.TryParse(FishingCountBox.Text.Trim(), out int parsed))
                count = Math.Clamp(parsed, 1, 999);

            HideImmediate();

            IntPtr game = _trackedHwnd();
            if (game != IntPtr.Zero)
                _windowManager.Activate(game);

            Fishing.Start(autoCast, count);
            UpdateFishingStatus();
        }

        /// <summary>F12：立即停止当前任务（钓鱼 / 脚本）。</summary>
        private void OnStopHotkey()
        {
            FishingController? fishing = _fishing;
            if (fishing != null && fishing.IsRunning)
            {
                fishing.Stop();
                UpdateFishingStatus();
            }

            if (_scripts?.IsRunning == true)
            {
                _scripts.Stop();
                UpdateScriptStatus();
            }
        }

        /// <summary>
        /// 把当前游戏窗口截图保存到配置中心的 debug 目录，便于反馈识别问题。
        /// 用 PrintWindow 截取，控制台覆盖在游戏上也不会截成控制台。
        /// </summary>
        private async void OnScreenshotClick(object sender, RoutedEventArgs e)
        {
            IntPtr hwnd = _trackedHwnd();
            if (hwnd == IntPtr.Zero)
            {
                ScreenshotButton.Content = "没有游戏窗口";
            }
            else
            {
                try
                {
                    var capture = new BitBltScreenCapture(_windowManager);
                    using Mat frame = capture.Capture(hwnd);
                    if (frame.Empty())
                    {
                        ScreenshotButton.Content = "截图失败";
                    }
                    else
                    {
                        string dir = NG_bear.core.Platform.AppPaths.Current.DebugDirectory;
                        Directory.CreateDirectory(dir);
                        string path = Path.Combine(dir, $"console_shot_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                        Cv2.ImWrite(path, frame);
                        ScreenshotButton.Content = "已保存";
                    }
                }
                catch
                {
                    ScreenshotButton.Content = "截图失败";
                }
            }

            await Task.Delay(1500);
            if (IsLoaded)
                ScreenshotButton.Content = "截图到 debug";
        }

        private void OnFishingStatusChanged()
        {
            Dispatcher.BeginInvoke(new Action(UpdateFishingStatus));
        }

        /// <summary>把托管器的最新阶段同步到按钮文案与状态文字。</summary>
        private void UpdateFishingStatus()
        {
            if (Fishing == null)
            {
                FishingToggleButton.Content = "开始钓鱼";
                FishingManualButton.Content = "手动抛竿";
                FishingStatusText.Text = "未启动";
                return;
            }

            bool manualRunning = Fishing.IsRunning && Fishing.IsManualMode;

            FishingToggleButton.Content = Fishing.IsRunning && !Fishing.IsManualMode ? "停止" : "开始钓鱼";
            FishingManualButton.Content = manualRunning ? "关闭手动" : "手动抛竿";
            FishingStatusText.Text = Fishing.StatusText;
        }

        // ===== 脚本页 =====

        private void OnScriptPickerChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncScriptPicker || _scripts == null) return;

            _scripts.Selected = ScriptPicker.SelectedItem as ScriptListItem;
            UpdateScriptStatus();
        }

        private void OnScriptRunClick(object sender, RoutedEventArgs e)
        {
            if (_scripts == null) return;

            if (_scripts.IsRunning)
            {
                _scripts.Stop();
                UpdateScriptStatus();
                return;
            }

            if (_scripts.Selected == null)
            {
                ScriptStatusText.Text = "先在主窗口「脚本」页建一份脚本";
                return;
            }

            HideImmediate();

            IntPtr game = _trackedHwnd();
            if (game != IntPtr.Zero)
                _windowManager.Activate(game);

            // 先保存再启动：控制台里看到的永远是磁盘上最新的那份
            bool started = _scripts.Start(game);
            if (!started) ScriptStatusText.Text = "启动失败：没有找到游戏窗口或已有任务在跑";

            UpdateScriptStatus();
        }

        private void OnScriptStopClick(object sender, RoutedEventArgs e)
        {
            _scripts?.Stop();
            UpdateScriptStatus();
        }

        private void OnScriptStateChanged()
        {
            Dispatcher.BeginInvoke(new Action(UpdateScriptStatus));
        }

        private void UpdateScriptStatus()
        {
            bool running = _scripts?.IsRunning == true;

            ScriptRunButton.Content = running ? "运行中" : "运行脚本";
            ScriptRunButton.IsEnabled = !running && _scripts?.Selected != null;
            ScriptStopButton.IsEnabled = running;
            ScriptStatusText.Text = _scripts?.StatusText ?? "未启动";
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
            => HideAnimated();

        // ===== 显隐 =====

        private void OpenWindow()
        {
            RefreshStateFromProvider();
            UpdateFishingStatus();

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

            if (GetCursorPos(out POINT cursor))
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
            _closed = true;
            UninstallKeyboardHook();

            // 窗口关闭后不再接收配置变更：否则静态事件会把已关闭的窗口（和它的热键绑定）一直留住
            HotkeySettings.Changed -= OnHotkeySettingsChanged;

            _f6Hotkey?.Dispose();
            _f6Hotkey = null;
            _f12Hotkey?.Dispose();
            _f12Hotkey = null;
            base.OnClosed(e);
        }
    }
}
