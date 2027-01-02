using NG_bear.core;
using NG_bear.core.Automation;
using NG_bear.core.Capture;
using NG_bear.core.Fishing;
using NG_bear.core.Hud;
using NG_bear.core.Launch;
using NG_bear.core.Map;
using Microsoft.Win32;
using NG_bear.core.MultiInstance;
using NG_bear.core.Platform;
using NG_bear.core.Plugins;
using NG_bear.core.Window;
using NG_bear.Views.Controls;
using NG_bear.Views.Dev;
using NG_bear.Views.Dialogs;
using NG_bear.Views.Pages;
using NG_bear.ViewModels;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using static NG_bear.core.Platform.NativeMethods;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Controls;
using CaptureMode = NG_bear.core.Capture.CaptureMode;

namespace NG_bear.Views.Windows
{
    public partial class MainWindow : FluentWindow
    {
        // 主控台（多开预览）开关热键：F9
        private const int PreviewFps = 5;

        private readonly HudManager _hudManager;
        private readonly IWindowManager _windowManager;
        private readonly GameInstanceManager _instanceManager;
        private readonly PluginHost _pluginHost;
        private readonly InputCompatService _inputCompatService;
        private readonly WaypointService _waypointService;
        private readonly WaypointPathService _waypointPathService;
        private readonly AccountManagerViewModel _accountViewModel;
        private readonly NotificationService _notificationService;
        private readonly CaptureSettings _captureSettings;
        private readonly IScreenCapture _capture;
        private readonly IFrameProvider _frameProvider;
        private readonly GameLaunchSettings _gameLaunchSettings;
        private readonly GameAnnouncementCloser _announcementCloser;

        // 标点页按需创建：没点过「地图标点」就不必先建一遍控件
        private WaypointManagerView? _waypointPage;

        // 账号管理页同样按需创建
        private AccountManagerView? _accountPage;

        // 样式目录页同样按需创建，只在按下 Ctrl+Shift+D 时使用
        private StyleCatalogView? _catalogPage;

        // 插件页同样按需创建
        private PluginManagerView? _pluginPage;

        // 设置页同样按需创建
        private SettingsView? _settingsPage;

        // 实时触发 / 独立任务 / 快捷键 / 脚本页
        private RealtimeTriggerView? _realtimePage;
        private IndependentTaskView? _independentPage;
        private HotkeySettingsView? _hotkeyPage;
        private ScriptManagerView? _scriptPage;

        // 脚本页的数据管家：脚本列表 + 块树，与 HUD 控制台共用同一个执行器
        private readonly ScriptEditorViewModel _scriptViewModel;

        // 钓鱼托管器：半自动与全自动两个页共用同一个实例
        private readonly FishingController _fishing;

        // 实时功能协调器：把启用配置翻译成辅助生命周期内的任务启停
        private readonly RealtimeTaskCoordinator _realtimeTaskCoordinator;

        // 运行中检测插件目录是否出现
        private DispatcherTimer? _pluginWatchTimer;

        // 游戏进程退出检测：辅助运行期间每秒检查一次，连续 5 秒检测不到进程才自动停止，
        // 避免游戏重启 / 闪退重开的瞬间被误判为「已关闭」
        private const int GameExitGraceSeconds = 5;
        private DispatcherTimer? _gameExitWatchTimer;
        private int _gameMissingSeconds;

        // 热键统一由 HotkeyService 轮询（F9 主控台 / Ctrl+Shift+D 样式目录）
        private readonly HotkeyService _hotkeyService;
        private IDisposable? _consoleHotkey;
        private IDisposable? _catalogHotkey;
        private bool _consoleVisible;

        // 多开控制台是否可用（同时存在两个及以上游戏窗口）；控制台默认隐藏，只看这个标记
        private bool _consoleAvailable;

        private bool _isRunning = false;

        // 截图模式下拉框的显示文本，顺序与 CaptureMode 的选项一一对应
        private static readonly (CaptureMode Mode, string Name)[] CaptureModeOptions =
        {
            (CaptureMode.BitBlt, "BitBlt"),
            (CaptureMode.PrintWindow, "PrintWindow（推荐）"),
            (CaptureMode.CopyFromScreen, "CopyFromScreen"),
        };

        // 左侧导航选中指示条：覆盖在 NavigationView 上，负责拉伸 / 移动动画
        private readonly NavSelectionIndicator _navIndicator;

        // 启动卡片截图设置当前是否展开（动画中途再次点击时以它为准确状态）
        private bool _startCardExpanded;

        public MainWindow(
            HudManager hudManager,
            IWindowManager windowManager,
            GameInstanceManager instanceManager,
            PluginHost pluginHost,
            InputCompatService inputCompatService,
            WaypointService waypointService,
            WaypointPathService waypointPathService,
            AccountManagerViewModel accountViewModel,
            FishingController fishing,
            RealtimeTaskCoordinator realtimeTaskCoordinator,
            ScriptEditorViewModel scriptViewModel,
            HotkeyService hotkeyService,
            NotificationService notificationService,
            CaptureSettings captureSettings,
            IScreenCapture capture,
            IFrameProvider frameProvider,
            GameLaunchSettings gameLaunchSettings,
            GameAnnouncementCloser announcementCloser)
        {
            InitializeComponent();

            _navIndicator = new NavSelectionIndicator(
                NavIndicatorHost,
                NavIndicator,
                NavIndicatorScale,
                NavSettings,
                NavDashboard,
                NavRealtime,
                NavTasks,
                NavScripts,
                NavWaypoints,
                NavHotkeys,
                NavAccounts,
                NavPlugins,
                NavSettings);

            // 首帧先压暗下移，Loaded 后淡入；避免启动时内容突然闪出
            Motion.PrepareWindowIn(RootLayout);
            Loaded += OnWindowLoaded;
            RootNavigation.SizeChanged += (_, _) => _navIndicator.Reposition();
            _hudManager = hudManager;
            _windowManager = windowManager;
            _instanceManager = instanceManager;
            _pluginHost = pluginHost;
            _inputCompatService = inputCompatService;
            _hotkeyService = hotkeyService;
            _notificationService = notificationService;
            _captureSettings = captureSettings;
            _capture = capture;
            _frameProvider = frameProvider;
            _gameLaunchSettings = gameLaunchSettings;
            _announcementCloser = announcementCloser;

            InitializeCaptureControls();
            InitializeGameLaunchControls();

            // 插件页只在存在插件目录时出现（程序目录旁或用户目录任一即可）
            NavPlugins.Visibility = _pluginHost.HasPluginDirectory
                ? Visibility.Visible
                : Visibility.Collapsed;

            // 运行中才安装插件的情况：动态检测目录出现，再提示以管理员身份重启
            if (NavPlugins.Visibility == Visibility.Collapsed)
                StartPluginWatcher();

            _waypointService = waypointService;
            _waypointPathService = waypointPathService;
            _accountViewModel = accountViewModel;
            _fishing = fishing;
            _realtimeTaskCoordinator = realtimeTaskCoordinator;
            _scriptViewModel = scriptViewModel;

            LoadBanner();
            ShowVersion();

            // 多开列表直接绑定实例集合；数量变化时更新标题
            InstanceList.ItemsSource = _instanceManager.AllInstances;
            _instanceManager.AllInstances.CollectionChanged += (_, _) => UpdateInstanceHeader();
            UpdateInstanceHeader();

            // 热键组合来自 HotkeySettings，用户修改后自动重新注册
            RegisterMainHotkeys();
            HotkeySettings.Changed += OnHotkeySettingsChanged;

            // 右键「完成调整」等入口也会改变编辑态，按钮文案由设置页同步
            // （HUD 布局入口已移到设置页，见 SettingsView）

            // 主窗口关闭后不再需要预览帧
            Closed += (_, _) =>
            {
                HotkeySettings.Changed -= OnHotkeySettingsChanged;
                _consoleHotkey?.Dispose();
                _consoleHotkey = null;
                _catalogHotkey?.Dispose();
                _catalogHotkey = null;
                StopGameExitWatch();
                _announcementCloser.Stop();
                _gameLaunchSettings.Changed -= OnGameLaunchSettingsChanged;
                _instanceManager.SetPreviewAll(false);

                // 退出时关掉拦截面，别把游戏留在“假装激活”的状态
                _inputCompatService.Disable();
            };

            // 最小化 / 隐藏时停止预览：没人看就不该继续抓帧
            StateChanged += OnWindowStateChanged;
            IsVisibleChanged += (_, _) => OnWindowStateChanged(this, EventArgs.Empty);
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            ScrollBarAutoHide.Attach(this);
            Motion.WindowIn(RootLayout);

            // 等首轮布局完成后再定位指示条，避免读到 0 高度
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _navIndicator.Initialize();
                Motion.AttachButtonFeedback(DashboardPage);
            }), DispatcherPriority.Loaded);
        }

        private void UpdateInstanceHeader()
        {
            int count = _instanceManager.AllInstances.Count;

            // 多开控制台默认隐藏：只有多开（两个及以上窗口）时才出现并开始预览
            SyncConsoleAvailability(count >= 2);

            InstanceHeaderText.Text =
                $"多开窗口：{count} · 按 {HotkeySettings.Describe(HotkeyAction.Console)} 唤出主控台"
                + (_consoleVisible ? " · 预览中" : "");
            EmptyInstanceHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 多开控制台的显隐与预览联动：
        ///   - 首次进入多开（≥2 个窗口）：显示卡片并自动开始 5fps 预览；
        ///   - 回到单窗口 / 无窗口：隐藏卡片并停止抓帧，不保留后台预览。
        /// 只在可用状态变化时执行，避免新窗口加入把用户手动关闭的预览又打开。
        /// </summary>
        private void SyncConsoleAvailability(bool available)
        {
            if (available == _consoleAvailable) return;

            _consoleAvailable = available;
            ConsoleCard.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

            if (available)
            {
                _consoleVisible = true;
                _instanceManager.SetPreviewAll(true, PreviewFps);
                return;
            }

            _consoleVisible = false;
            _instanceManager.SetPreviewAll(false);
        }

        /// <summary>按 HotkeySettings 注册主窗口热键；设置变更后重新调用</summary>
        private void RegisterMainHotkeys()
        {
            _consoleHotkey?.Dispose();
            _catalogHotkey?.Dispose();
            _consoleHotkey = null;
            _catalogHotkey = null;

            // 主控台只在辅助运行中且存在多开窗口时生效；样式目录任何时候都能开
            _consoleHotkey = _hotkeyService.Register(
                HotkeySettings.Get(HotkeyAction.Console), ToggleConsole,
                () => _isRunning && _consoleAvailable);
            _catalogHotkey = _hotkeyService.Register(
                HotkeySettings.Get(HotkeyAction.Catalog), ShowStyleCatalog);

            UpdateHotkeyHints();
        }

        private void OnHotkeySettingsChanged()
        {
            Dispatcher.BeginInvoke(new Action(RegisterMainHotkeys));
        }

        /// <summary>把标题栏和首页横幅里的热键提示同步成当前设置</summary>
        private void UpdateHotkeyHints()
        {
            string console = HotkeySettings.Describe(HotkeyAction.Console);
            ConsoleHotkeyText.Text = console;
            BannerHotkeyText.Text = $"{console} · 实时多开预览";
        }

        /// <summary>导航：回到启动页</summary>
        private void OnNavDashboardClick(object sender, RoutedEventArgs e) => ShowDashboard();

        /// <summary>导航：账号管理页</summary>
        private void OnNavAccountsClick(object sender, RoutedEventArgs e) => ShowAccounts();

        /// <summary>导航：地图标点页</summary>
        private void OnNavWaypointsClick(object sender, RoutedEventArgs e) => ShowWaypoints();

        /// <summary>导航：实时触发页</summary>
        private void OnNavRealtimeClick(object sender, RoutedEventArgs e) => ShowRealtime();

        /// <summary>导航：独立任务页</summary>
        private void OnNavTasksClick(object sender, RoutedEventArgs e) => ShowIndependentTasks();

        /// <summary>导航：脚本页</summary>
        private void OnNavScriptsClick(object sender, RoutedEventArgs e) => ShowScripts();

        /// <summary>导航：快捷键页</summary>
        private void OnNavHotkeysClick(object sender, RoutedEventArgs e) => ShowHotkeys();

        /// <summary>导航：插件页（只有安装插件后才会出现）</summary>
        private void OnNavPluginsClick(object sender, RoutedEventArgs e) => ShowPlugins();

        /// <summary>导航：设置页</summary>
        private void OnNavSettingsClick(object sender, RoutedEventArgs e) => ShowSettings();

        private void ShowDashboard()
        {
            SetActiveNav(NavDashboard);

            bool alreadyVisible = DashboardPage.Visibility == Visibility.Visible;
            PageHost.Visibility = Visibility.Collapsed;
            DashboardPage.Visibility = Visibility.Visible;

            if (alreadyVisible) return;

            Motion.PageIn(DashboardPage);
            Dispatcher.BeginInvoke(
                new Action(() => Motion.AttachButtonFeedback(DashboardPage)),
                DispatcherPriority.Loaded);
        }

        /// <summary>切换内容页：页面只创建一次，每次进入播放淡入过渡。</summary>
        private void PresentPage(FrameworkElement page)
        {
            bool alreadyVisible = PageHost.Visibility == Visibility.Visible
                && ReferenceEquals(PageHost.Content, page);

            PageHost.Content = page;
            ScrollBarAutoHide.Attach(page);
            DashboardPage.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Visible;

            if (alreadyVisible) return;

            Motion.PageIn(page);
            Dispatcher.BeginInvoke(
                new Action(() => Motion.AttachButtonFeedback(page)),
                DispatcherPriority.Loaded);
        }

        private void ShowAccounts()
        {
            SetActiveNav(NavAccounts);

            // 页面只创建一次：数据管家是单例，账号改动不用每次重建。
            _accountPage ??= new AccountManagerView(_accountViewModel);
            PresentPage(_accountPage);
        }

        private void ShowWaypoints()
        {
            SetActiveNav(NavWaypoints);

            // 首次进入才创建页面：WaypointService 由 DI 传进来，页面内部再用它查数据
            _waypointPage ??= new WaypointManagerView(_waypointService, _waypointPathService);
            PresentPage(_waypointPage);
        }

        private void ShowRealtime()
        {
            SetActiveNav(NavRealtime);

            _realtimePage ??= new RealtimeTriggerView(_realtimeTaskCoordinator);
            PresentPage(_realtimePage);
        }

        private void ShowIndependentTasks()
        {
            SetActiveNav(NavTasks);

            _independentPage ??= new IndependentTaskView(_fishing, _windowManager, _instanceManager);
            PresentPage(_independentPage);
        }

        private void ShowScripts()
        {
            SetActiveNav(NavScripts);

            if (_scriptPage == null)
            {
                _scriptViewModel.Reload();
                _scriptPage = new ScriptManagerView(_scriptViewModel, _windowManager, _instanceManager, _frameProvider);
            }

            PresentPage(_scriptPage);
        }

        private void ShowHotkeys()        {
            SetActiveNav(NavHotkeys);

            _hotkeyPage ??= new HotkeySettingsView(_hotkeyService);
            PresentPage(_hotkeyPage);
        }

        private void ShowPlugins()
        {
            SetActiveNav(NavPlugins);

            _pluginPage ??= new PluginManagerView(_pluginHost, _inputCompatService);
            PresentPage(_pluginPage);
        }

        private void ShowSettings()
        {
            SetActiveNav(NavSettings);

            _settingsPage ??= new SettingsView(_notificationService, _hudManager);
            PresentPage(_settingsPage);
        }

        /// <summary>
        /// 运行中检测插件目录：用户装上插件后显示「插件」导航，并提示重启加载。
        /// 主程序自身只读目录，不加载、不注入。
        /// </summary>
        private void StartPluginWatcher()
        {
            _pluginWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _pluginWatchTimer.Tick += OnPluginWatchTick;
            _pluginWatchTimer.Start();
        }

        private void OnPluginWatchTick(object? sender, EventArgs e)
        {
            if (!Directory.Exists(_pluginHost.InstallDirectory))
                return;

            _pluginWatchTimer?.Stop();
            _pluginWatchTimer = null;
            NavPlugins.Visibility = Visibility.Visible;

            // 只有目录、还没有 DLL 时只放出导航，不打扰用户
            if (Directory.GetFiles(_pluginHost.InstallDirectory, "*.dll").Length == 0)
                return;

            PromptPluginRestart();
        }

        private void PromptPluginRestart()
        {
            string adminHint = IsElevated() ? "" : "，并以管理员身份运行";
            bool restart = MessageDialog.Show(
                this,
                "插件已安装",
                "检测到插件已安装。\n\n" +
                $"需要重启助手{adminHint}后插件才会加载；" +
                "否则后台功能仍然不可用。\n\n是否现在重启？",
                MessageDialogButtons.Confirm,
                MessageDialogIcon.Info,
                "立即重启");

            if (!restart)
            {
                MessageDialog.Show(
                    this,
                    "提示",
                    "可以在方便时关闭助手，再以管理员身份重新启动。");
                return;
            }

            string exePath = Environment.ProcessPath
                ?? Path.Combine(AppContext.BaseDirectory, "NG_bear.exe");
            try
            {
                Process.Start(new ProcessStartInfo(exePath)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = AppContext.BaseDirectory
                });
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                MessageDialog.Show(
                    this,
                    "重启失败",
                    $"重启失败：{ex.Message}\n请手动以管理员身份重新启动助手。",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
            }
        }

        private static bool IsElevated()
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        /// <summary>
        /// NavigationView 按页面类型驱动选中态；这里的页面是手动挂载的，
        /// 所以显式设置 IsActive，保证左侧高亮跟随当前内容。
        /// </summary>
        private void SetActiveNav(NavigationViewItem? active)
        {
            NavDashboard.IsActive = ReferenceEquals(active, NavDashboard);
            NavRealtime.IsActive = ReferenceEquals(active, NavRealtime);
            NavTasks.IsActive = ReferenceEquals(active, NavTasks);
            NavWaypoints.IsActive = ReferenceEquals(active, NavWaypoints);
            NavHotkeys.IsActive = ReferenceEquals(active, NavHotkeys);
            NavAccounts.IsActive = ReferenceEquals(active, NavAccounts);
            NavPlugins.IsActive = ReferenceEquals(active, NavPlugins);
            NavSettings.IsActive = ReferenceEquals(active, NavSettings);

            _navIndicator.Select(active, animate: true);
        }

        /// <summary>加载首页横幅；文件缺失或解码失败时保留设计变量里的渐变兜底</summary>
        private void LoadBanner()
        {
            string bannerPath = Path.Combine(AppContext.BaseDirectory, "Assets", "banner_main.jpg");
            if (!File.Exists(bannerPath)) return;

            try
            {
                var bitmap = new BitmapImage();
                using (var stream = File.OpenRead(bannerPath))
                {
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                }

                BannerBorder.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            }
            catch (Exception ex)
            {
                // 壁纸只是装饰：解码失败时保持渐变底，不影响主界面启动
                Debug.WriteLine($"加载首页横幅失败：{ex.Message}");
            }
        }

        private void ShowVersion()
        {
            var version = typeof(MainWindow).Assembly.GetName().Version;
            VersionTextBlock.Text = version is null
                ? "v1.0"
                : $"v{version.Major}.{version.Minor}.{version.Build}";
        }

        /// <summary>把内部样式目录显示在页面宿主里；不加入左侧导航，也不改变业务状态</summary>
        private void ShowStyleCatalog()
        {
            SetActiveNav(null);

            _catalogPage ??= new StyleCatalogView();
            PresentPage(_catalogPage);
        }

        /// <summary>
        /// F9 行为：多开时唤出主控台并按 5fps 开启所有窗口预览；再按一次只关闭预览，
        /// 不隐藏主窗口（主窗口是唯一可关闭程序的入口，隐藏后用户会以为程序已退出）。
        /// 控制台在多开时已自动开始预览，所以 F9 每次都先把主窗口带回前台，再切换预览。
        /// 单窗口 / 未运行辅助时控制台不存在，按键直接忽略。
        /// </summary>
        private void ToggleConsole()
        {
            if (!_consoleAvailable) return;

            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            Show();
            Activate();

            if (_consoleVisible)
            {
                _consoleVisible = false;
                _instanceManager.SetPreviewAll(false);
                UpdateInstanceHeader();
                return;
            }

            _consoleVisible = true;
            _instanceManager.SetPreviewAll(true, PreviewFps);
            UpdateInstanceHeader();
        }

        /// <summary>主窗口被最小化 / 隐藏时停止预览，避免无人观看还在抓帧</summary>
        private void OnWindowStateChanged(object? sender, EventArgs e)
        {
            if (_consoleVisible && (WindowState == WindowState.Minimized || !IsVisible))
            {
                _consoleVisible = false;
                _instanceManager.SetPreviewAll(false);
                UpdateInstanceHeader();
            }
        }

        /// <summary>卡片头点击：展开 / 收起截图设置。</summary>
        private void OnStartCardHeaderClick(object sender, MouseButtonEventArgs e)
        {
            _startCardExpanded = !_startCardExpanded;
            Motion.SetExpanded(StartSettingsPanel, _startCardExpanded);
            Motion.Rotate(StartExpandRotate, _startCardExpanded);
        }

        // 启动/停止 逻辑。
        // 勾选「同时启动游戏」时：直接启动游戏 exe（工作目录=游戏目录），等游戏窗口出现后自动挂载辅助；
        // 未勾选时：保持旧行为，只挂载已经启动的游戏窗口。
        private async void OnToggleRunClick(object sender, RoutedEventArgs e)
        {
            if (_isRunning)
            {
                // 停止辅助
                StopHelper();
                return;
            }

            // 已经进入游戏：直接挂载
            var hwnd = _windowManager.FindWindow(GameProfile.ProcessName);
            if (hwnd != IntPtr.Zero)
            {
                StartHelper(hwnd);
                return;
            }

            // 游戏进程已启动但主窗口还没出来（还在加载）：保留 30 秒等待，
            // 让用户不必卡着时间点「挂载辅助」
            if (IsGameProcessRunning())
            {
                ToggleRunButton.IsEnabled = false; // 禁用按钮防抖
                RunButtonText.Text = "等待游戏窗口...";

                try
                {
                    IntPtr gameHwnd = await WaitForGameWindowAsync(GameProfile.ProcessName, 30);
                    if (gameHwnd != IntPtr.Zero)
                    {
                        StartHelper(gameHwnd);
                    }
                    else
                    {
                        UpdateUI(false);
                        MessageDialog.Show(this, "提示",
                            "等待游戏窗口超时，请确认游戏是否正常启动。",
                            MessageDialogButtons.Ok,
                            MessageDialogIcon.Warning);
                    }
                }
                finally
                {
                    ToggleRunButton.IsEnabled = true;
                }

                return;
            }

            // 没有游戏进程：按「同时启动游戏」开关决定是否直接拉起游戏
            if (_gameLaunchSettings.LaunchWithGame)
            {
                await LaunchGameAndStartHelperAsync();
                return;
            }

            UpdateUI(false);
            MessageDialog.Show(this, "提示",
                "请先启动游戏，再点「启动」；也可以在启动页展开设置中开启「同时启动游戏」。",
                MessageDialogButtons.Ok,
                MessageDialogIcon.Warning);
        }

        private async Task LaunchGameAndStartHelperAsync()
        {
            string? exePath = _gameLaunchSettings.ResolveGameExePath(redetect: true);
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                UpdateLaunchPathStatus(exePath);
                UpdateUI(false);
                MessageDialog.Show(this, "未找到游戏",
                    "没有自动识别到 netcraft.exe。\n请在启动页展开设置里点「浏览」选择游戏安装位置。",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
                return;
            }

            ToggleRunButton.IsEnabled = false;
            RunButtonText.Text = "启动游戏...";

            try
            {
                try
                {
                    // 公告监听要在启动前挂上，才能捕获游戏启动阶段的 Notice 响应
                    if (_gameLaunchSettings.AutoCloseAnnouncement)
                        _announcementCloser.Start(IntPtr.Zero, exePath);

                    string workDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
                    Process.Start(new ProcessStartInfo(exePath)
                    {
                        WorkingDirectory = workDir,
                        Arguments = "updater=1",
                        UseShellExecute = false,
                    });
                }
                catch (Exception ex)
                {
                    _announcementCloser.Stop();
                    UpdateUI(false);
                    MessageDialog.Show(this, "启动游戏失败",
                        $"无法启动游戏：{ex.Message}\n路径：{exePath}",
                        MessageDialogButtons.Ok,
                        MessageDialogIcon.Warning);
                    return;
                }

                RunButtonText.Text = "等待游戏窗口...";
                IntPtr gameHwnd = await WaitForGameWindowAsync(GameProfile.ProcessName, 90);
                if (gameHwnd != IntPtr.Zero)
                {
                    StartHelper(gameHwnd);
                }
                else
                {
                    _announcementCloser.Stop();
                    UpdateUI(false);
                    MessageDialog.Show(this, "提示",
                        "游戏已启动，但等待游戏窗口超时，请确认游戏是否正常进入登录界面。",
                        MessageDialogButtons.Ok,
                        MessageDialogIcon.Warning);
                }
            }
            finally
            {
                ToggleRunButton.IsEnabled = true;
                if (!_isRunning) UpdateUI(false);
            }
        }

        // ===== 启动页：同时启动游戏 / 游戏安装位置 / 自动关闭公告 =====

        private void InitializeGameLaunchControls()
        {
            string? path = _gameLaunchSettings.ResolveGameExePath();
            LaunchWithGameSwitch.IsChecked = _gameLaunchSettings.LaunchWithGame;
            AutoCloseAnnouncementSwitch.IsChecked = _gameLaunchSettings.AutoCloseAnnouncement;
            GameExePathBox.Text = path ?? "";
            UpdateLaunchDetailVisibility();
            UpdateLaunchPathStatus(path);
            UpdateStartCardCaption();
            _gameLaunchSettings.Changed += OnGameLaunchSettingsChanged;
        }

        private void OnGameLaunchSettingsChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) SyncGameLaunchControls();
            else dispatcher.BeginInvoke(new Action(SyncGameLaunchControls));
        }

        private void SyncGameLaunchControls()
        {
            LaunchWithGameSwitch.IsChecked = _gameLaunchSettings.LaunchWithGame;
            AutoCloseAnnouncementSwitch.IsChecked = _gameLaunchSettings.AutoCloseAnnouncement;
            if (!GameExePathBox.IsKeyboardFocusWithin)
                GameExePathBox.Text = _gameLaunchSettings.GameExePath;
            UpdateLaunchDetailVisibility();
            UpdateLaunchPathStatus(_gameLaunchSettings.GameExePath);
            UpdateStartCardCaption();
        }

        private void UpdateLaunchDetailVisibility()
        {
            LaunchDetailPanel.Visibility = _gameLaunchSettings.LaunchWithGame
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void UpdateStartCardCaption()
        {
            StartCardCaptionText.Text = _gameLaunchSettings.LaunchWithGame
                ? "点击「启动」会先自动启动游戏，再挂载辅助。"
                : "先启动游戏，再点右侧按钮；展开可开启「同时启动游戏」。";
        }

        private void UpdateLaunchPathStatus(string? path)
        {
            if (GameLocator.IsValidExe(path))
            {
                GamePathStatusText.Text = $"已识别游戏：{path}";
                GamePathStatusText.Foreground = TryFindResource("AppTextSecondaryBrush") as Brush;
            }
            else if (string.IsNullOrWhiteSpace(path))
            {
                GamePathStatusText.Text = "尚未识别到游戏程序，请点「自动识别」或「浏览」选择 netcraft.exe。";
                GamePathStatusText.Foreground = TryFindResource("AppWarningBrush") as Brush
                    ?? TryFindResource("AppTextSecondaryBrush") as Brush;
            }
            else
            {
                GamePathStatusText.Text = $"路径无效：{path}";
                GamePathStatusText.Foreground = TryFindResource("AppWarningBrush") as Brush
                    ?? TryFindResource("AppTextSecondaryBrush") as Brush;
            }
        }

        private void OnLaunchWithGameSwitchClick(object sender, RoutedEventArgs e)
        {
            bool enabled = LaunchWithGameSwitch.IsChecked == true;
            _gameLaunchSettings.SetLaunchWithGame(enabled);
            if (enabled)
            {
                string? path = _gameLaunchSettings.ResolveGameExePath(redetect: true);
                GameExePathBox.Text = path ?? "";
                UpdateLaunchPathStatus(path);
            }
            UpdateLaunchDetailVisibility();
            UpdateStartCardCaption();
        }

        private void OnAutoCloseAnnouncementSwitchClick(object sender, RoutedEventArgs e)
        {
            _gameLaunchSettings.SetAutoCloseAnnouncement(AutoCloseAnnouncementSwitch.IsChecked == true);
        }

        private void OnAutoDetectGamePathClick(object sender, RoutedEventArgs e)
        {
            string? path = _gameLaunchSettings.ResolveGameExePath(redetect: true);
            GameExePathBox.Text = path ?? "";
            UpdateLaunchPathStatus(path);
        }

        private void OnBrowseGameExeClick(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择游戏程序 netcraft.exe",
                Filter = "奶块游戏 (netcraft.exe)|netcraft.exe|可执行文件 (*.exe)|*.exe",
                CheckFileExists = true,
            };
            try
            {
                string? current = GameLocator.NormalizeCandidate(GameExePathBox.Text);
                if (current != null)
                {
                    dialog.InitialDirectory = Path.GetDirectoryName(current);
                    dialog.FileName = Path.GetFileName(current);
                }
            }
            catch
            {
                // 忽略初始目录异常
            }

            if (dialog.ShowDialog(this) != true) return;
            _gameLaunchSettings.SetGameExePath(dialog.FileName);
            GameExePathBox.Text = _gameLaunchSettings.GameExePath;
            UpdateLaunchPathStatus(_gameLaunchSettings.GameExePath);
        }

        private void OnGameExePathLostFocus(object sender, RoutedEventArgs e)
        {
            string text = GameExePathBox.Text?.Trim() ?? "";
            if (string.Equals(text, _gameLaunchSettings.GameExePath, StringComparison.OrdinalIgnoreCase)) return;
            _gameLaunchSettings.SetGameExePath(text);
            GameExePathBox.Text = _gameLaunchSettings.GameExePath;
            UpdateLaunchPathStatus(_gameLaunchSettings.GameExePath);
        }

        // 辅助方法：启动管理器并更新 UI。gameHwnd 就是本次启动的那个游戏窗口，
        // 后台兼容插件只对它注入一次。
        private void StartHelper(IntPtr gameHwnd)
        {
            // 点击「启动」后再把游戏窗口切到前台（最小化的会先还原）。
            // 此时用户刚点过本程序按钮，本进程持有前台权，切换不会被系统前台锁拒绝。
            _windowManager.Activate(gameHwnd);

            _inputCompatService.InjectForGame(gameHwnd);
            if (_gameLaunchSettings.AutoCloseAnnouncement && !_announcementCloser.IsRunning)
            {
                string? exePath = _gameLaunchSettings.ResolveGameExePath()
                    ?? _gameLaunchSettings.GameExePath;
                _announcementCloser.Start(gameHwnd, exePath);
            }
            _hudManager.Start();
            _isRunning = true;
            StartGameExitWatch();
            UpdateUI(true);

            // 截图与输入能力已就绪：按已保存的启用配置恢复实时任务
            _realtimeTaskCoordinator.OnHelperStarted();
        }

        /// <summary>
        /// 辅助运行期间监听游戏进程：每秒检查一次，连续 5 秒都检测不到
        /// netcraft.exe 才判定游戏已关闭，自动停止 HUD / 识别 / 后台服务。
        /// 主窗口保留，状态栏提示后用户可以直接重新启动辅助或拉起游戏。
        /// </summary>
        private void StartGameExitWatch()
        {
            _gameMissingSeconds = 0;
            if (_gameExitWatchTimer != null) return;

            _gameExitWatchTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _gameExitWatchTimer.Tick += OnGameExitWatchTick;
            _gameExitWatchTimer.Start();
        }

        private void StopGameExitWatch()
        {
            _gameMissingSeconds = 0;

            if (_gameExitWatchTimer == null) return;

            _gameExitWatchTimer.Stop();
            _gameExitWatchTimer.Tick -= OnGameExitWatchTick;
            _gameExitWatchTimer = null;
        }

        private void OnGameExitWatchTick(object? sender, EventArgs e)
        {
            if (!_isRunning)
            {
                StopGameExitWatch();
                return;
            }

            if (IsGameProcessRunning())
            {
                _gameMissingSeconds = 0;
                return;
            }

            _gameMissingSeconds++;
            if (_gameMissingSeconds < GameExitGraceSeconds) return;

            StopHelperAfterGameExit();
        }

        /// <summary>游戏进程是否还在（按进程名判断，最小化 / 隐藏窗口不影响结论）</summary>
        private static bool IsGameProcessRunning()
        {
            string name = GameProfile.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? GameProfile.ProcessName[..^4]
                : GameProfile.ProcessName;

            Process[] processes = Process.GetProcessesByName(name);
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                // 每次轮询都会新建 Process 对象，必须立刻释放句柄
                foreach (Process process in processes)
                    process.Dispose();
            }
        }

        /// <summary>游戏已关闭：停止辅助（HUD 与识别全部退出），主窗口保留</summary>
        private void StopHelperAfterGameExit()
        {
            StopHelper();
        }

        /// <summary>
        /// 统一的辅助停止入口：用户点击停止、游戏退出都走这里，
        /// 保证实时任务与截图 / 输入能力的关闭顺序一致。
        /// </summary>
        private void StopHelper()
        {
            if (!_isRunning) return;

            // 先复位运行标记，避免停止过程中再次进入
            _isRunning = false;
            _announcementCloser.Stop();
            StopGameExitWatch();

            // 先停实时任务，再关闭截图与输入基础能力
            _realtimeTaskCoordinator.OnHelperStopped();

            _hudManager.Stop();
            _inputCompatService.Disable();
            UpdateUI(false);
        }

        // 辅助方法：统一更新启停按钮
        private void UpdateUI(bool running)
        {
            if (running)
            {
                RunButtonIcon.Symbol = SymbolRegular.Dismiss24;
                RunButtonText.Text = "停止";
                ToggleRunButton.Appearance = ControlAppearance.Danger;
            }
            else
            {
                RunButtonIcon.Symbol = SymbolRegular.Play24;
                RunButtonText.Text = "启动";
                ToggleRunButton.Appearance = ControlAppearance.Primary;
            }
        }

        // ===== 测试图像捕获 =====

        /// <summary>初始化启动卡片里的截图设置控件。</summary>
        private void InitializeCaptureControls()
        {
            CaptureModeCombo.ItemsSource = CaptureModeOptions.Select(o => o.Name).ToArray();

            int index = Array.FindIndex(
                CaptureModeOptions, o => o.Mode == _captureSettings.Mode);
            CaptureModeCombo.SelectedIndex = index >= 0 ? index : 1;

            CaptureIntervalInput.Text = _captureSettings.IntervalMs.ToString();
        }

        private void OnCaptureModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            int index = CaptureModeCombo.SelectedIndex;
            if (index < 0 || index >= CaptureModeOptions.Length) return;

            _captureSettings.SetMode(CaptureModeOptions[index].Mode);
        }

        private void OnCaptureIntervalKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            e.Handled = true;
            CommitCaptureInterval();
        }

        private void OnCaptureIntervalLostFocus(object sender, RoutedEventArgs e)
            => CommitCaptureInterval();

        private void CommitCaptureInterval()
        {
            if (!int.TryParse(CaptureIntervalInput.Text.Trim(), out int milliseconds))
            {
                CaptureIntervalInput.Text = _captureSettings.IntervalMs.ToString();
                return;
            }

            _captureSettings.SetIntervalMs(milliseconds);
            CaptureIntervalInput.Text = _captureSettings.IntervalMs.ToString();
        }

        /// <summary>选择窗口 → 截取单帧 → 新窗口预览，不改动游戏进程或 HUD。</summary>
        private async void OnCaptureTestClick(object sender, RoutedEventArgs e)
        {
            IReadOnlyList<CaptureWindowEntry> windows;
            try
            {
                // 枚举窗口要查询每个进程名，放到后台避免点击后界面卡住
                windows = await Task.Run(VisibleWindowCatalog.GetVisibleWindows);
            }
            catch (Exception ex)
            {
                MessageDialog.Show(this, "测试图像捕获",
                    $"枚举窗口失败：{ex.Message}",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
                return;
            }

            if (windows.Count == 0)
            {
                MessageDialog.Show(this, "测试图像捕获", "没有找到可捕获的窗口。");
                return;
            }

            var picker = new CaptureTargetWindow(windows) { Owner = this };
            if (picker.ShowDialog() != true || picker.SelectedWindow == null)
                return;

            var target = picker.SelectedWindow;
            try
            {
                Task<(BitmapSource? Bitmap, int Width, int Height)> captureTask = Task.Run(() =>
                {
                    // 单帧测试使用独立捕获实例：不与实时识别共享缓存锁，避免互相等待
                    using var capture = new BitBltScreenCapture(_windowManager, _captureSettings);
                    using var frame = capture.Capture(target.Handle);
                    if (frame.Empty()) return ((BitmapSource?)null, 0, 0);

                    return (FrameImage.ToBitmapSource(frame), frame.Width, frame.Height);
                });

                // PrintWindow 遇到无响应窗口可能一直不返回，最多等 8 秒
                Task completed = await Task.WhenAny(captureTask, Task.Delay(TimeSpan.FromSeconds(8)));
                if (!ReferenceEquals(completed, captureTask))
                {
                    _ = captureTask.ContinueWith(t => _ = t.Exception,
                        TaskContinuationOptions.OnlyOnFaulted);
                    MessageDialog.Show(this, "测试图像捕获",
                        "捕获超时：目标窗口可能没有响应。",
                        MessageDialogButtons.Ok,
                        MessageDialogIcon.Warning);
                    return;
                }

                (BitmapSource? bitmap, int width, int height) = await captureTask;

                if (bitmap == null)
                {
                    MessageDialog.Show(this, "测试图像捕获",
                        "捕获失败：目标窗口没有返回画面。",
                        MessageDialogButtons.Ok,
                        MessageDialogIcon.Warning);
                    return;
                }

                var preview = new CapturePreviewWindow(bitmap, target.Title, width, height)
                {
                    Owner = this
                };
                preview.Show();
            }
            catch (Exception ex)
            {
                MessageDialog.Show(this, "测试图像捕获",
                    $"捕获失败：{ex.Message}",
                    MessageDialogButtons.Ok,
                    MessageDialogIcon.Warning);
            }
        }

        // 轮询等待游戏主窗口出现：返回找到的窗口句柄；
        // 超时或游戏进程提前退出返回 IntPtr.Zero
        private async Task<IntPtr> WaitForGameWindowAsync(string processName, int timeoutSeconds)
        {
            for (int i = 0; i < timeoutSeconds; i++)
            {
                var hwnd = _windowManager.FindWindow(processName);
                if (hwnd != IntPtr.Zero) return hwnd;

                // 游戏闪退 / 用户关掉进程：没必要再等满超时
                if (!IsGameProcessRunning()) return IntPtr.Zero;

                await Task.Delay(1000); // 每次等 1 秒
            }
            return IntPtr.Zero;
        }
    }
}
