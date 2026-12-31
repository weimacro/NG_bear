using NG_bear.core.Inventory;
using NG_bear.core.Window;
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.Views.Windows
{
    /// <summary>
    /// 检测到背包 / 储物箱界面时弹出的「识别」浮窗。
    /// 独立顶层窗口（与标点 HUD 同款 HUD 样式），直接接收鼠标点击；
    /// 定位、显隐与扫描状态由 HudManager 的 InventoryOverlayCoordinator 驱动。
    /// </summary>
    public partial class InventoryScanButtonWindow : Window
    {
        private readonly IWindowManager _windowManager;
        private readonly InventoryRecognitionService _service;

        private bool _visible;
        private bool _showingScanning;
        private int _lastX = int.MinValue;
        private int _lastY = int.MinValue;

        public InventoryScanButtonWindow(IWindowManager windowManager, InventoryRecognitionService service)
        {
            InitializeComponent();

            _windowManager = windowManager;
            _service = service;
        }

        /// <summary>
        /// 先 Show 一次拿到句柄：设置工具窗口样式 / 不抢焦点，再隐藏等待检测结果。
        /// 必须在 HudManager 创建 HUD 窗口时调用一次。
        /// </summary>
        public void InitializeHidden()
        {
            InputMethod.SetIsInputMethodEnabled(this, false);

            if (!IsVisible) Show();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetHudStyles(hwnd);
                // 点击识别不抢游戏焦点：窗口照常收鼠标事件，键盘焦点留在游戏
                _windowManager.SetNoActivate(hwnd, true);
            }

            Hide();
            _visible = false;
            Opacity = 1;
        }

        /// <summary>显示并按屏幕物理像素定位到面板右侧；scanning 为 true 时按钮变为「识别中…」并禁用。</summary>
        public void ShowAt(bool scanning, int screenX, int screenY)
        {
            UpdateScanState(scanning);

            if (screenX != _lastX || screenY != _lastY)
            {
                _lastX = screenX;
                _lastY = screenY;

                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, screenX, screenY, 0, 0,
                        SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                }
            }

            if (!_visible)
            {
                Show();
                _visible = true;
            }
        }

        /// <summary>收起浮窗（界面关闭、切走窗口、拖动游戏窗口等）。</summary>
        public void HideButton()
        {
            if (!_visible && !IsVisible) return;

            _visible = false;
            _lastX = int.MinValue;
            _lastY = int.MinValue;
            if (IsVisible) Hide();
        }

        private void UpdateScanState(bool scanning)
        {
            if (_showingScanning == scanning) return;

            _showingScanning = scanning;
            ScanButton.IsEnabled = !scanning;
            ScanButton.Content = scanning ? "识别中…" : "识别";
        }

        private void OnScanClick(object sender, RoutedEventArgs e)
        {
            _service.RequestScan();
        }
    }
}
