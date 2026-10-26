using NG_bear.core;
using NG_bear.core.Window;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Wpf.Ui.Controls;

namespace NG_bear
{
    public partial class MainWindow : FluentWindow
    {
        // 游戏路径的持久化位置：与账号文件同目录（%AppData%\NG_bear\）
        private static readonly string SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NG_bear");
        private static readonly string GamePathFile = Path.Combine(SettingsDirectory, "game_path.txt");

        private readonly HudManager _hudManager;
        private readonly IWindowManager _windowManager;
        private bool _isRunning = false;

        public MainWindow(HudManager hudManager, IWindowManager windowManager)
        {
            InitializeComponent();
            _hudManager = hudManager;
            _windowManager = windowManager;

            // 右键「完成调整」等入口也会改变编辑态，按钮文案跟着同步
            _hudManager.LogEditModeChanged += OnLogEditModeChanged;

            // 上次选过的路径要记住，省得每次重新浏览
            if (File.Exists(GamePathFile))
            {
                GamePathTextBox.Text = File.ReadAllText(GamePathFile);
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
            StatusTextBlock.Foreground = System.Windows.Media.Brushes.Orange;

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
                StatusTextBlock.Foreground = System.Windows.Media.Brushes.MediumSeaGreen;
            }
            else
            {
                ToggleRunButton.Content = "启动游戏并挂载辅助";
                ToggleRunButton.Appearance = ControlAppearance.Primary;
                StatusTextBlock.Text = statusText;
                StatusTextBlock.Foreground = System.Windows.Media.Brushes.Gray;
            }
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
