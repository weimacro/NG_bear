using NG_bear.core.Inventory;
using NG_bear.core.Logging;
using NG_bear.core.Window;
using NG_bear.Views.Windows;
using System;
using System.Drawing;
using System.Windows.Interop;

namespace NG_bear.core.Hud
{
    /// <summary>
    /// 「识别」浮窗的协调者：创建 / 关闭窗口、跟随物品识别服务的状态显隐、
    /// 把检测到的面板锚点换算成屏幕坐标并贴着面板右侧摆放。
    /// HudManager 只决定「什么时候该收起 / 恢复」，窗口与位置细节都留在这里。
    /// </summary>
    public sealed class InventoryOverlayCoordinator
    {
        private readonly IWindowManager _windowManager;
        private readonly InventoryRecognitionService _service;
        private readonly Func<IntPtr> _trackedHwnd;
        private readonly ILogService _log;

        private InventoryScanButtonWindow? _window;
        private InventoryStockHudWindow? _stockWindow;
        private InventoryHighlightWindow? _highlightWindow;

        // 切走窗口 / 布局编辑 / 拖动游戏窗口期间强制收起，恢复后重新按服务状态判断
        private bool _suppressed;

        public InventoryOverlayCoordinator(
            IWindowManager windowManager,
            InventoryRecognitionService service,
            Func<IntPtr> trackedHwnd,
            ILogService log)
        {
            _windowManager = windowManager;
            _service = service;
            _trackedHwnd = trackedHwnd;
            _log = log;
        }

        /// <summary>和统一 HUD 窗口一起创建：先 Show 一次拿句柄、设样式并登记前台豁免，再隐藏。</summary>
        public void Create()
        {
            if (_window != null) return;

            _window = new InventoryScanButtonWindow(_windowManager, _service)
            {
                ShowActivated = false,
            };
            _window.InitializeHidden();

            IntPtr hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd != IntPtr.Zero)
                _windowManager.RegisterForegroundExempt(hwnd);

            // 打开储物箱时显示在游戏画面左侧的「已有库存」HUD
            _stockWindow = new InventoryStockHudWindow(_windowManager, _service)
            {
                ShowActivated = false,
            };
            _stockWindow.InitializeHidden();

            IntPtr stockHwnd = new WindowInteropHelper(_stockWindow).Handle;
            if (stockHwnd != IntPtr.Zero)
                _windowManager.RegisterForegroundExempt(stockHwnd);

            // 纯视觉模式物品追踪：游戏画面上框出匹配需求材料的格子
            _highlightWindow = new InventoryHighlightWindow(_windowManager)
            {
                ShowActivated = false,
            };
            _highlightWindow.InitializeHidden();

            IntPtr highlightHwnd = new WindowInteropHelper(_highlightWindow).Handle;
            if (highlightHwnd != IntPtr.Zero)
                _windowManager.RegisterForegroundExempt(highlightHwnd);

            _service.StateChanged += OnServiceStateChanged;
            if (_service.Tracking != null)
                _service.Tracking.VisibleChanged += OnTrackingVisibleChanged;
        }

        /// <summary>关闭窗口并注销前台豁免（必须在统一 HUD 窗口销毁之前调用）。</summary>
        public void Close()
        {
            _service.StateChanged -= OnServiceStateChanged;
            if (_service.Tracking != null)
                _service.Tracking.VisibleChanged -= OnTrackingVisibleChanged;

            if (_highlightWindow != null)
            {
                IntPtr highlightHwnd = new WindowInteropHelper(_highlightWindow).Handle;
                if (highlightHwnd != IntPtr.Zero)
                    _windowManager.UnregisterForegroundExempt(highlightHwnd);
                _highlightWindow.Close();
                _highlightWindow = null;
            }

            if (_stockWindow != null)
            {
                IntPtr stockHwnd = new WindowInteropHelper(_stockWindow).Handle;
                if (stockHwnd != IntPtr.Zero)
                    _windowManager.UnregisterForegroundExempt(stockHwnd);
                _stockWindow.Close();
                _stockWindow = null;
            }

            if (_window == null) return;

            IntPtr hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd != IntPtr.Zero)
                _windowManager.UnregisterForegroundExempt(hwnd);

            _window.Close();
            _window = null;
        }

        /// <summary>游戏窗口移动 / 界面变化后重新定位（未显示时也会尝试按最新状态显示）。</summary>
        public void UpdatePlacement() => Refresh();

        /// <summary>立即收起（切走窗口 / 拖动游戏窗口 / 布局编辑时用）。</summary>
        public void HideImmediate()
        {
            _suppressed = true;
            _window?.HideButton();
            _stockWindow?.HideHud();
            _highlightWindow?.HideHighlights();
        }

        /// <summary>从其他窗口返回游戏 / 拖动结束后恢复显示判断。</summary>
        public void Restore()
        {
            _suppressed = false;
            Refresh();
        }

        private void OnServiceStateChanged() => ScheduleRefresh();

        private void OnTrackingVisibleChanged() => ScheduleRefresh();

        private void ScheduleRefresh()
        {
            var window = _window;
            if (window == null) return;

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            if (dispatcher.CheckAccess())
                Refresh();
            else
                dispatcher.BeginInvoke(new Action(Refresh));
        }

        private void Refresh()
        {
            var window = _window;
            if (window == null) return;

            if (_suppressed || !_service.IsRunning || !_service.TryGetAnchor(out int right, out int top, out int frameWidth, out int frameHeight))
            {
                HideAll();
                return;
            }

            IntPtr hwnd = _trackedHwnd();
            if (hwnd == IntPtr.Zero)
            {
                HideAll();
                return;
            }

            // 游戏在后台 / 本程序主界面在前台时收起；前台是本程序的 HUD 豁免窗口时保持
            if (!_windowManager.IsForeground(hwnd) && !_windowManager.IsForegroundExempt())
            {
                HideAll();
                return;
            }

            Rectangle client = _windowManager.GetClientScreenRect(hwnd);
            if (client.Width <= 0 || client.Height <= 0)
            {
                HideAll();
                return;
            }

            // 检测锚点是捕获帧（客户区物理像素）坐标；与当前客户区尺寸不一致时按比例换算
            double sx = frameWidth > 0 ? client.Width / (double)frameWidth : 1.0;
            double sy = frameHeight > 0 ? client.Height / (double)frameHeight : 1.0;
            double dpi = 1.0;
            try
            {
                dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
            }
            catch
            {
                // 窗口尚未完成初始化时按 1.0 处理
            }

            int gapX = (int)Math.Round(8 * dpi);
            int offsetY = (int)Math.Round(4 * dpi);

            int x = client.X + (int)Math.Round(right * sx) + gapX;
            int y = client.Y + (int)Math.Round(top * sy) + offsetY;

            window.ShowAt(_service.IsScanning, x, y);

            // 已有库存 HUD：只有仓库模式（箱子位置插件已启用）且打开储物箱时显示在游戏画面左侧
            if (_stockWindow != null)
            {
                if (_service.IsWarehouseMode && _service.CurrentPanel == InventoryPanelKind.Chest)
                {
                    int stockX = client.X + (int)Math.Round(12 * dpi);
                    int stockY = client.Y + (int)Math.Round(top * sy);
                    int minY = client.Y + (int)Math.Round(8 * dpi);
                    if (stockY < minY) stockY = minY;
                    _stockWindow.ShowAt(stockX, stockY);
                }
                else
                {
                    _stockWindow.HideHud();
                }
            }

            // 纯视觉模式物品追踪：只在游戏画面框选匹配需求材料的格子
            if (_highlightWindow != null)
            {
                if (!_service.IsWarehouseMode && _service.Tracking != null)
                {
                    ItemTrackingSummary tracking = _service.Tracking.GetSummary();
                    if (tracking.Highlights.Count > 0)
                        _highlightWindow.ShowHighlights(tracking, client);
                    else
                        _highlightWindow.HideHighlights();
                }
                else
                {
                    _highlightWindow.HideHighlights();
                }
            }
        }

        private void HideAll()
        {
            _window?.HideButton();
            _stockWindow?.HideHud();
            _highlightWindow?.HideHighlights();
        }
    }
}
