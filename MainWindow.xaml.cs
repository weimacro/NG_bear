using NG_bear.core;
using NG_bear.core.Map;
using NG_bear.core.MultiInstance;
using NG_bear.core.Window;
using NG_bear.Views.Dev;
using NG_bear.Views.Pages;
using NG_bear.ViewModels;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace NG_bear
{
    public partial class MainWindow : FluentWindow
    {
        // 主控台（多开预览）开关热键：F9。
        // 方向模块的测试阶段切换已改用 F10，避免一次按键触发两件事。
        private const int VkF9 = 0x78;
        private const int PreviewFps = 5;

        // 内部样式目录快捷键：Ctrl+Shift+D（开发用，不进入正式导航）
        private const int VkControl = 0x11;
        private const int VkShift = 0x10;
        private const int VkD = 0x44;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        // 游戏路径的持久化位置：与账号文件同目录（%AppData%\NG_bear\）
        private static readonly string SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NG_bear");
        private static readonly string GamePathFile = Path.Combine(SettingsDirectory, "game_path.txt");

        private readonly HudManager _hudManager;
        private readonly IWindowManager _windowManager;
        private readonly GameInstanceManager _instanceManager;
        private readonly WaypointService _waypointService;
        private readonly WaypointPathService _waypointPathService;
        private readonly AccountManagerViewModel _accountViewModel;

        // 标点页按需创建：没点过「地图标点」就不必先建一遍控件
        private WaypointManagerView? _waypointPage;

        // 账号管理页同样按需创建
        private AccountManagerView? _accountPage;

        // 样式目录页同样按需创建，只在按下 Ctrl+Shift+D 时使用
        private StyleCatalogView? _catalogPage;

        // F9 轮询：与方向模块一样用 GetAsyncKeyState，不注册全局热键、不改变游戏输入
        private DispatcherTimer? _consoleHotkeyTimer;
        private bool _consoleKeyDown;
        private bool _consoleVisible;
        private bool _catalogKeyDown;

        private bool _isRunning = false;

        public MainWindow(
            HudManager hudManager,
            IWindowManager windowManager,
            GameInstanceManager instanceManager,
            WaypointService waypointService,
            WaypointPathService waypointPathService,
            AccountManagerViewModel accountViewModel)
        {
            InitializeComponent();
            _hudManager = hudManager;
            _windowManager = windowManager;
            _instanceManager = instanceManager;
            _waypointService = waypointService;
            _waypointPathService = waypointPathService;
            _accountViewModel = accountViewModel;

            // 多开列表直接绑定实例集合；数量变化时更新标题
            InstanceList.ItemsSource = _instanceManager.AllInstances;
            _instanceManager.AllInstances.CollectionChanged += (_, _) => UpdateInstanceHeader();
            UpdateInstanceHeader();

            StartConsoleHotkey();

            // 右键「完成调整」等入口也会改变编辑态，按钮文案跟着同步
            _hudManager.LogEditModeChanged += OnLogEditModeChanged;

            // 主窗口关闭后不再需要预览帧
            Closed += (_, _) =>
            {
                StopConsoleHotkey();
                _instanceManager.SetPreviewAll(false);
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
            InstanceHeaderText.Text =
                $"多开窗口：{_instanceManager.AllInstances.Count}（F9 唤出主控台 / 关闭预览）"
                + (_consoleVisible ? " · 预览中" : "");
        }

        /// <summary>导航：回到仪表盘</summary>
        private void OnNavDashboardClick(object sender, RoutedEventArgs e) => ShowDashboard();

        /// <summary>导航：账号管理页</summary>
        private void OnNavAccountsClick(object sender, RoutedEventArgs e) => ShowAccounts();

        /// <summary>导航：地图标点页</summary>
        private void OnNavWaypointsClick(object sender, RoutedEventArgs e) => ShowWaypoints();

        private void ShowDashboard()
        {
            PageHost.Visibility = Visibility.Collapsed;
            DashboardPage.Visibility = Visibility.Visible;
        }

        private void ShowAccounts()
        {
            // 页面只创建一次：数据管家是单例，账号改动不用每次重建。
            // 但每次进入都必须重新挂到 PageHost，否则会停留在上一个页面
            _accountPage ??= new AccountManagerView(_accountViewModel);
            PageHost.Content = _accountPage;

            DashboardPage.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Visible;
        }

        private void ShowWaypoints()
        {
            // 首次进入才创建页面：WaypointService 由 DI 传进来，页面内部再用它查数据
            _waypointPage ??= new WaypointManagerView(_waypointService, _waypointPathService);
            PageHost.Content = _waypointPage;

            DashboardPage.Visibility = Visibility.Collapsed;
            PageHost.Visibility = Visibility.Visible;
        }

        private void StartConsoleHotkey()
        {
            if (_consoleHotkeyTimer != null) return;

            _consoleHotkeyTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _consoleHotkeyTimer.Tick += (_, _) => PollConsoleHotkey();
            _consoleHotkeyTimer.Start();
        }

        private void StopConsoleHotkey()
        {
            if (_consoleHotkeyTimer == null) return;

            _consoleHotkeyTimer.Stop();
            _consoleHotkeyTimer = null;
        }

        private void PollConsoleHotkey()
        {
            bool down = (GetAsyncKeyState(VkF9) & 0x8000) != 0;
            bool pressed = down && !_consoleKeyDown;
            _consoleKeyDown = down;

            // 辅助没启动时按 F9 不做事：没有实例，打开也只是一块空面板
            if (pressed && _isRunning) ToggleConsole();

            // 样式目录：Ctrl+Shift+D，任何时候都能打开（开发速查）
            bool catalogDown = IsKeyDown(VkControl) && IsKeyDown(VkShift) && IsKeyDown(VkD);
            bool catalogPressed = catalogDown && !_catalogKeyDown;
            _catalogKeyDown = catalogDown;

            if (catalogPressed) ShowStyleCatalog();
        }

        private static bool IsKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        /// <summary>把内部样式目录显示在页面宿主里；不加入左侧导航，也不改变业务状态</summary>
        private void ShowStyleCatalog()
        {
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
                _hudManager.Stop();
                _isRunning = false;
                UpdateUI(false, "已停止");
                return;
            }

            // 检查游戏是否已经在运行
            var hwnd = _windowManager.FindWindow("netcraft.exe");
            if (hwnd != IntPtr.Zero)
            {
                // 游戏已开着，直接挂载
                StartHelper("运行中 - 监听登录界面");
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
                bool found = await WaitForGameWindowAsync("netcraft.exe", 30);

                if (found)
                {
                    StartHelper("运行中 - 监听登录界面");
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

        // 辅助方法：启动管理器并更新 UI
        private void StartHelper(string statusText)
        {
            _hudManager.Start();
            _isRunning = true;
            UpdateUI(true, statusText);
        }

        // 辅助方法：统一更新按钮和状态栏
        private void UpdateUI(bool running, string statusText)
        {
            if (running)
            {
                ToggleRunButton.Content = "停止辅助";
                ToggleRunButton.Appearance = ControlAppearance.Danger;
                StatusTextBlock.Text = statusText;
                StatusTextBlock.Foreground = GetBrush("AppSuccessBrush", Brushes.MediumSeaGreen);
            }
            else
            {
                ToggleRunButton.Content = "启动游戏并挂载辅助";
                ToggleRunButton.Appearance = ControlAppearance.Primary;
                StatusTextBlock.Text = statusText;
                StatusTextBlock.Foreground = GetBrush("AppTextMutedBrush", Brushes.Gray);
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

        // 轮询等待窗口出现
        private async Task<bool> WaitForGameWindowAsync(string processName, int timeoutSeconds)
        {
            for (int i = 0; i < timeoutSeconds; i++)
            {
                var hwnd = _windowManager.FindWindow(processName);
                if (hwnd != IntPtr.Zero) return true;
                await Task.Delay(1000); // 每次等 1 秒
            }
            return false;
        }
    }
}
