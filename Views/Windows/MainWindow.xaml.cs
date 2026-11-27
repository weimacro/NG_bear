using NG_bear.core;
using NG_bear.core.Hud;
using NG_bear.core.Map;
using NG_bear.core.MultiInstance;
using NG_bear.core.Platform;
using NG_bear.core.Plugins;
using NG_bear.core.Window;
using NG_bear.Views.Dev;
using NG_bear.Views.Pages;
using NG_bear.ViewModels;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using static NG_bear.core.Platform.NativeMethods;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Windows
{
    public partial class MainWindow : FluentWindow
    {
        // 主控台（多开预览）开关热键：F9
        private const int PreviewFps = 5;

        // 游戏路径的持久化位置：与账号文件同目录（%AppData%\NG_bear\）
        private static readonly string SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NG_bear");
        private static readonly string GamePathFile = Path.Combine(SettingsDirectory, "game_path.txt");

        private readonly HudManager _hudManager;
        private readonly IWindowManager _windowManager;
        private readonly GameInstanceManager _instanceManager;
        private readonly PluginHost _pluginHost;
        private readonly InputCompatService _inputCompatService;
        private readonly WaypointService _waypointService;
        private readonly WaypointPathService _waypointPathService;
        private readonly AccountManagerViewModel _accountViewModel;
        private readonly NotificationService _notificationService;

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

        private bool _isRunning = false;

        public MainWindow(
            HudManager hudManager,
            IWindowManager windowManager,
            GameInstanceManager instanceManager,
            PluginHost pluginHost,
            InputCompatService inputCompatService,
            WaypointService waypointService,
            WaypointPathService waypointPathService,
            AccountManagerViewModel accountViewModel,
            HotkeyService hotkeyService,
            NotificationService notificationService)
        {
            InitializeComponent();
            _hudManager = hudManager;
            _windowManager = windowManager;
            _instanceManager = instanceManager;
            _pluginHost = pluginHost;
            _inputCompatService = inputCompatService;
            _hotkeyService = hotkeyService;
            _notificationService = notificationService;

            // 插件页只在用户安装了可选插件后出现：默认不显示，首页不再挂任何插件入口
            NavPlugins.Visibility = Directory.Exists(_pluginHost.InstallDirectory)
                ? Visibility.Visible
                : Visibility.Collapsed;

            // 运行中才安装插件的情况：动态检测目录出现，再提示以管理员身份重启
            if (NavPlugins.Visibility == Visibility.Collapsed)
                StartPluginWatcher();

            _waypointService = waypointService;
            _waypointPathService = waypointPathService;
            _accountViewModel = accountViewModel;

            LoadBanner();
            ShowVersion();

            // 多开列表直接绑定实例集合；数量变化时更新标题
            InstanceList.ItemsSource = _instanceManager.AllInstances;
            _instanceManager.AllInstances.CollectionChanged += (_, _) => UpdateInstanceHeader();
            UpdateInstanceHeader();

            // F9 只在辅助运行中生效；Ctrl+Shift+D 是开发用样式目录，任何时候都能开
            _consoleHotkey = _hotkeyService.Register(
                new[] { VirtualKeys.F9 }, ToggleConsole, () => _isRunning);
            _catalogHotkey = _hotkeyService.Register(
                new[] { VirtualKeys.Control, VirtualKeys.Shift, VirtualKeys.D }, ShowStyleCatalog);

            // 右键「完成调整」等入口也会改变编辑态，按钮文案跟着同步
            _hudManager.LogEditModeChanged += OnLogEditModeChanged;
            UpdateResetLayoutVisibility();

            // 主窗口关闭后不再需要预览帧
            Closed += (_, _) =>
            {
                _consoleHotkey?.Dispose();
                _consoleHotkey = null;
                _catalogHotkey?.Dispose();
                _catalogHotkey = null;
                StopGameExitWatch();
                _instanceManager.SetPreviewAll(false);

                // 退出时关掉拦截面，别把游戏留在“假装激活”的状态
                _inputCompatService.Disable();
            };

            // 最小化 / 隐藏时停止预览：没人看就不该继续抓帧
            StateChanged += OnWindowStateChanged;
            IsVisibleChanged += (_, _) => OnWindowStateChanged(this, EventArgs.Empty);

            // 上次选过的路径要记住，省得每次重新浏览
            if (File.Exists(GamePathFile))
            {
                GamePathTextBox.Text = File.ReadAllText(GamePathFile);
            }
        }

        private void UpdateInstanceHeader()
        {
            int count = _instanceManager.AllInstances.Count;
            InstanceHeaderText.Text =
                $"多开窗口：{count} · 按 F9 唤出主控台"
                + (_consoleVisible ? " · 预览中" : "");
            EmptyInstanceHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>导航：回到启动页</summary>
        private void OnNavDashboardClick(object sender, RoutedEventArgs e) => ShowDashboard();

        /// <summary>导航：账号管理页</summary>
        private void OnNavAccountsClick(object sender, RoutedEventArgs e) => ShowAccounts();

        /// <summary>导航：地图标点页</summary>
        private void OnNavWaypointsClick(object sender, RoutedEventArgs e) => ShowWaypoints();

        /// <summary>导航：插件页（只有安装插件后才会出现）</summary>
        private void OnNavPluginsClick(object sender, RoutedEventArgs e) => ShowPlugins();

        /// <summary>导航：设置页</summary>
        private void OnNavSettingsClick(object sender, RoutedEventArgs e) => ShowSettings();

        private void ShowDashboard()
        {
            SetActiveNav(NavDashboard);
            PageHost.Visibility = Visibility.Collapsed;
            DashboardPage.Visibility = Visibility.Visible;
        }

        private void ShowAccounts()
        {
            SetActiveNav(NavAccounts);

            // 页面只创建一次：数据管家是单例，账号改动不用每次重建。
            // 但每次进入都必须重新挂到 PageHost，否则会停留在上一个页面
            _accountPage ??= new AccountManagerView(_accountViewModel);
            PageHost.Content = _accountPage;

            DashboardPage.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Visible;
        }

        private void ShowWaypoints()
        {
            SetActiveNav(NavWaypoints);

            // 首次进入才创建页面：WaypointService 由 DI 传进来，页面内部再用它查数据
            _waypointPage ??= new WaypointManagerView(_waypointService, _waypointPathService);
            PageHost.Content = _waypointPage;

            DashboardPage.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Visible;
        }

        private void ShowPlugins()
        {
            SetActiveNav(NavPlugins);

            _pluginPage ??= new PluginManagerView(_pluginHost, _inputCompatService);
            PageHost.Content = _pluginPage;

            DashboardPage.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Visible;
        }

        private void ShowSettings()
        {
            SetActiveNav(NavSettings);

            _settingsPage ??= new SettingsView(_notificationService);
            PageHost.Content = _settingsPage;

            DashboardPage.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Visible;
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
            var result = System.Windows.MessageBox.Show(
                "检测到插件已安装。\n\n" +
                $"需要重启助手{adminHint}后插件才会加载；" +
                "否则后台功能仍然不可用。\n\n是否现在重启？",
                "插件已安装",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Information);

            if (result != System.Windows.MessageBoxResult.Yes)
            {
                System.Windows.MessageBox.Show(
                    "可以在方便时关闭助手，再以管理员身份重新启动。",
                    "提示",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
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
                System.Windows.MessageBox.Show(
                    $"重启失败：{ex.Message}\n请手动以管理员身份重新启动助手。",
                    "重启失败",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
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
            NavAccounts.IsActive = ReferenceEquals(active, NavAccounts);
            NavWaypoints.IsActive = ReferenceEquals(active, NavWaypoints);
            NavPlugins.IsActive = ReferenceEquals(active, NavPlugins);
            NavSettings.IsActive = ReferenceEquals(active, NavSettings);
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
            PageHost.Content = _catalogPage;

            DashboardPage.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// F9 行为：唤出主控台并按 5fps 开启所有窗口预览；再按一次只关闭预览，
        /// 不隐藏主窗口（主窗口是唯一可关闭程序的入口，隐藏后用户会以为程序已退出）。
        /// </summary>
        private void ToggleConsole()
        {
            if (_consoleVisible)
            {
                _consoleVisible = false;
                _instanceManager.SetPreviewAll(false);
                UpdateInstanceHeader();
                return;
            }

            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            Show();
            Activate();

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

        /// <summary>开关日志 / 地图悬浮层的布局编辑</summary>
        private void OnEditLogLayoutClick(object sender, RoutedEventArgs e)
        {
            if (!_isRunning)
            {
                System.Windows.MessageBox.Show("请先启动辅助，HUD 悬浮层才会出现。", "提示",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return;
            }

            _hudManager.SetLogEditMode(!_hudManager.IsLogEditMode);
        }

        private void OnLogEditModeChanged(bool editing)
        {
            EditLogLayoutButton.Content = editing ? "完成 HUD 布局调整" : "调整 HUD 布局";
            UpdateResetLayoutVisibility();
        }

        /// <summary>把日志 / 地图面板恢复到默认位置</summary>
        private void OnResetHudLayoutClick(object sender, RoutedEventArgs e)
        {
            _hudManager.ResetLayout();
            UpdateResetLayoutVisibility();
        }

        /// <summary>只有调整过布局才显示「重置位置」</summary>
        private void UpdateResetLayoutVisibility()
        {
            ResetHudLayoutButton.Visibility = _hudManager.HasCustomLayout()
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        // 选择游戏路径
        private void OnBrowseClick(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择游戏执行文件",
                Filter = "可执行文件 (*.exe)|*.exe"
            };

            if (dialog.ShowDialog() == true)
            {
                GamePathTextBox.Text = dialog.FileName;

                Directory.CreateDirectory(SettingsDirectory);
                File.WriteAllText(GamePathFile, dialog.FileName);
            }
        }

        // 启动/停止 逻辑
        private async void OnToggleRunClick(object sender, RoutedEventArgs e)
        {
            if (_isRunning)
            {
                // 停止辅助
                StopGameExitWatch();
                _hudManager.Stop();
                _inputCompatService.Disable();
                _isRunning = false;
                UpdateUI(false, "已停止");
                UpdateResetLayoutVisibility();
                return;
            }

            // 检查游戏是否已经在运行
            var hwnd = _windowManager.FindWindow("netcraft.exe");
            if (hwnd != IntPtr.Zero)
            {
                // 游戏已开着，直接挂载
                StartHelper("运行中 - 监听登录界面", hwnd);
                return;
            }

            // 游戏没开，检查路径
            if (string.IsNullOrWhiteSpace(GamePathTextBox.Text))
            {
                System.Windows.MessageBox.Show("请先选择游戏路径！", "提示", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            // 启动游戏并等待
            ToggleRunButton.IsEnabled = false; // 禁用按钮防抖
            StatusTextBlock.Text = "正在启动游戏...";
            StatusTextBlock.Foreground = GetBrush("AppWarningBrush", Brushes.Orange);
            StatusDot.Fill = GetBrush("AppWarningBrush", Brushes.Orange);

            try
            {
                // 拉起游戏进程
                Process.Start(new ProcessStartInfo
                {
                    FileName = GamePathTextBox.Text,
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(GamePathTextBox.Text)
                });

                // 异步等待窗口出现（最多30秒）
                StatusTextBlock.Text = "等待游戏窗口加载...";
                IntPtr gameHwnd = await WaitForGameWindowAsync("netcraft.exe", 30);

                if (gameHwnd != IntPtr.Zero)
                {
                    StartHelper("运行中 - 监听登录界面", gameHwnd);
                }
                else
                {
                    UpdateUI(false, "启动超时：未检测到游戏窗口");
                    System.Windows.MessageBox.Show("游戏启动超时，请检查游戏是否正常打开。", "错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                UpdateUI(false, "启动失败");
                System.Windows.MessageBox.Show($"启动游戏失败：\n{ex.Message}", "错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
            finally
            {
                ToggleRunButton.IsEnabled = true;
            }
        }

        // 辅助方法：启动管理器并更新 UI。gameHwnd 就是本次启动的那个游戏窗口，
        // 后台兼容插件只对它注入一次。
        private void StartHelper(string statusText, IntPtr gameHwnd)
        {
            _inputCompatService.InjectForGame(gameHwnd);
            _hudManager.Start();
            _isRunning = true;
            StartGameExitWatch();
            UpdateUI(true, statusText);
            UpdateResetLayoutVisibility();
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

        /// <summary>游戏已关闭：停止辅助（HUD 与识别全部退出），主窗口保留并更新状态</summary>
        private void StopHelperAfterGameExit()
        {
            // 先复位运行标记再 Stop：Stop 会清空实例集合，避免再次进入停止流程
            _isRunning = false;
            StopGameExitWatch();
            _hudManager.Stop();
            _inputCompatService.Disable();
            UpdateUI(false, "游戏已关闭，辅助已停止");
            UpdateResetLayoutVisibility();
        }

        // 辅助方法：统一更新按钮和状态栏
        private void UpdateUI(bool running, string statusText)
        {
            if (running)
            {
                RunButtonIcon.Symbol = SymbolRegular.Dismiss24;
                RunButtonText.Text = "停止辅助";
                ToggleRunButton.Appearance = ControlAppearance.Danger;
                StatusTextBlock.Text = statusText;
                StatusTextBlock.Foreground = GetBrush("AppSuccessBrush", Brushes.MediumSeaGreen);
                StatusDot.Fill = GetBrush("AppSuccessBrush", Brushes.MediumSeaGreen);
            }
            else
            {
                RunButtonIcon.Symbol = SymbolRegular.Play24;
                RunButtonText.Text = "启动游戏并挂载辅助";
                ToggleRunButton.Appearance = ControlAppearance.Primary;
                StatusTextBlock.Text = statusText;
                StatusTextBlock.Foreground = GetBrush("AppTextMutedBrush", Brushes.Gray);
                StatusDot.Fill = GetBrush("AppTextMutedBrush", Brushes.Gray);
            }
        }

        /// <summary>
        /// 从设计变量里取画笔。资源缺失时退回传入的默认值，
        /// 避免样式字典调整期间因为缺键直接抛异常。
        /// </summary>
        private Brush GetBrush(string resourceKey, Brush fallback)
        {
            return TryFindResource(resourceKey) as Brush ?? fallback;
        }

        // 轮询等待窗口出现：返回找到的窗口句柄，超时返回 IntPtr.Zero
        private async Task<IntPtr> WaitForGameWindowAsync(string processName, int timeoutSeconds)
        {
            for (int i = 0; i < timeoutSeconds; i++)
            {
                var hwnd = _windowManager.FindWindow(processName);
                if (hwnd != IntPtr.Zero) return hwnd;
                await Task.Delay(1000); // 每次等 1 秒
            }
            return IntPtr.Zero;
        }
    }
}
