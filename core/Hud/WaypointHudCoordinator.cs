using NG_bear.core.Map;
using NG_bear.core.Platform;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using NG_bear.Views.Hud;
using NG_bear.Views.Windows;
using System;
using System.Windows.Interop;

namespace NG_bear.core.Hud
{
    /// <summary>
    /// 独立标点 HUD 窗口的协调者：创建、随前台实例换数据源、贴靠地图面板、收放与关闭。
    /// HudManager 只决定「什么时候该显示 / 收起」，窗口生命周期和位置细节都留在这里。
    /// </summary>
    public class WaypointHudCoordinator
    {
        private readonly IWindowManager _windowManager;
        private readonly WaypointService _waypointService;
        private readonly WaypointPathService _pathService;
        private readonly HotkeyService _hotkeyService;
        private readonly Func<IntPtr> _trackedHwnd;
        private readonly NotificationService _notificationService;

        private WaypointHudWindow? _window;

        public WaypointHudCoordinator(
            IWindowManager windowManager,
            WaypointService waypointService,
            WaypointPathService pathService,
            HotkeyService hotkeyService,
            Func<IntPtr> trackedHwnd,
            NotificationService notificationService)
        {
            _windowManager = windowManager;
            _waypointService = waypointService;
            _pathService = pathService;
            _hotkeyService = hotkeyService;
            _trackedHwnd = trackedHwnd;
            _notificationService = notificationService;
        }

        /// <summary>
        /// 和统一 HUD 窗口一起创建：先 Show 一次拿到句柄，设置样式 / 登记前台豁免后再隐藏。
        /// </summary>
        public void Create(MapViewModel activeMap, MapHudView mapHud)
        {
            if (_window != null) return;

            _window = new WaypointHudWindow(
                _windowManager, _waypointService, _pathService, _hotkeyService, _notificationService)
            {
                ShowActivated = false,
                // V 只在游戏前台（或前台是本程序 HUD）时响应，避免在主界面输入时误触发
                CanHandleHotkey = () =>
                {
                    IntPtr hwnd = _trackedHwnd();
                    return hwnd != IntPtr.Zero
                        && (_windowManager.IsForeground(hwnd)
                            || _windowManager.IsForegroundExempt());
                }
            };

            _window.Attach(activeMap, mapHud);
            _window.InitializeHidden();

            IntPtr hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetHudStyles(hwnd);
                _windowManager.RegisterForegroundExempt(hwnd);
            }
        }

        /// <summary>前台实例切换：标点 HUD 跟着换数据源</summary>
        public void Attach(MapViewModel activeMap, MapHudView mapHud)
            => _window?.Attach(activeMap, mapHud);

        /// <summary>贴到地图面板正下方</summary>
        public void UpdatePlacement() => _window?.UpdatePlacement();

        /// <summary>标点面板当前是否处于固定显示状态（切窗口时用来存快照）</summary>
        public bool IsOpen => _window?.IsOpen == true;

        /// <summary>从其他窗口返回游戏：按切换前的快照重新固定显示</summary>
        public void RestoreOpen() => _window?.RestoreOpen();

        /// <summary>立即收起（游戏不在前台 / 拖动游戏窗口 / 布局编辑）</summary>
        public void HideImmediate() => _window?.HideImmediate();

        /// <summary>
        /// 地图面板显示时贴靠；地图收起时跟着收（录制 / 追踪运行中由窗口自己判断不打断）
        /// </summary>
        public void SyncVisibility(bool mapVisible)
        {
            if (mapVisible)
                _window?.UpdatePlacement();
            else
                _window?.HideIfIdle();
        }

        /// <summary>关闭窗口并注销前台豁免（必须在统一 HUD 窗口销毁之前调用）</summary>
        public void Close()
        {
            if (_window == null) return;

            IntPtr hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd != IntPtr.Zero)
                _windowManager.UnregisterForegroundExempt(hwnd);

            _window.Close();
            _window = null;
        }
    }
}
