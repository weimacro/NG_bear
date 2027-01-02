using NG_bear.core.Fishing;
using NG_bear.core.Logging;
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
    /// HUD 控制台（F6）的协调者：窗口创建、三个区块开关、雷达档位请求、布局编辑入口、显隐快照。
    ///
    /// 与 <see cref="WaypointHudCoordinator"/> 同一模式：HudManager 只决定「什么时候显示 / 收起」，
    /// 控制台自己的窗口生命周期、开关状态与交互细节都留在这里。
    /// </summary>
    public sealed class HudConsoleCoordinator
    {
        private readonly IWindowManager _windowManager;
        private readonly HotkeyService _hotkeyService;
        private readonly ILogService _logService;
        private readonly Func<IntPtr> _trackedHwnd;
        private readonly Func<bool> _isEditMode;
        private readonly Func<RadarSizePreset> _currentRadarSize;
        private readonly FishingController _fishing;
        private readonly ScriptEditorViewModel _scriptEditor;
        private readonly NG_bear.core.Inventory.ItemTrackingService? _tracking;

        private HudConsoleWindow? _window;

        public HudConsoleCoordinator(
            IWindowManager windowManager,
            HotkeyService hotkeyService,
            ILogService logService,
            Func<IntPtr> trackedHwnd,
            Func<bool> isEditMode,
            Func<RadarSizePreset> currentRadarSize,
            FishingController fishing,
            ScriptEditorViewModel scriptEditor,
            NG_bear.core.Inventory.ItemTrackingService? tracking = null)
        {
            _windowManager = windowManager;
            _hotkeyService = hotkeyService;
            _logService = logService;
            _trackedHwnd = trackedHwnd;
            _isEditMode = isEditMode;
            _currentRadarSize = currentRadarSize;
            _fishing = fishing;
            _scriptEditor = scriptEditor;
            _tracking = tracking;
        }

        // ===== 三个区块总闸（控制台开关状态归控制台自己持有）=====
        public bool AccountHudEnabled { get; private set; } = true;
        public bool LogHudEnabled { get; private set; } = true;
        public bool MapHudEnabled { get; private set; } = true;

        public bool IsOpen => _window?.IsOpen == true;

        /// <summary>某个区块开关变化（HudManager 据此重算显隐并写日志）。</summary>
        public event Action<HudConsoleSection, bool>? SectionEnabledChanged;

        /// <summary>用户请求切换雷达尺寸档位（HudManager 负责应用与写日志）。</summary>
        public event Action<RadarSizePreset>? RadarSizeRequested;

        /// <summary>用户在控制台点「调整布局 / 完成调整」。</summary>
        public event Action? LayoutEditRequested;

        /// <summary>
        /// 创建控制台窗口：先 Show 一次拿句柄、设样式并登记前台豁免，
        /// 这样它被激活时状态机不会把主 HUD 当成「游戏切走了」。
        /// </summary>
        public void Create()
        {
            if (_window != null) return;

            var window = new HudConsoleWindow(_windowManager, _hotkeyService, _trackedHwnd, _logService)
            {
                ShowActivated = false,
                Fishing = _fishing,
                Scripts = _scriptEditor,
                Tracking = _tracking,
            };

            // F6 只在游戏前台（或前台是本程序 HUD）时响应，主界面输入时不会误触
            window.CanHandleHotkey = () =>
            {
                IntPtr hwnd = _trackedHwnd();
                return hwnd != IntPtr.Zero
                    && (_windowManager.IsForeground(hwnd) || _windowManager.IsForegroundExempt());
            };

            window.StateProvider = () =>
                (AccountHudEnabled, LogHudEnabled, MapHudEnabled, _isEditMode(), _currentRadarSize());

            window.SectionEnabledChanged += OnSectionEnabledChanged;
            window.RadarSizeRequested += size => RadarSizeRequested?.Invoke(size);
            window.LayoutEditRequested += () => LayoutEditRequested?.Invoke();

            window.InitializeHidden();

            IntPtr consoleHwnd = new WindowInteropHelper(window).Handle;
            if (consoleHwnd != IntPtr.Zero)
            {
                _windowManager.SetHudStyles(consoleHwnd);
                _windowManager.RegisterForegroundExempt(consoleHwnd);
            }

            _window = window;
            SyncState();
            UpdatePlacement();
        }

        /// <summary>控制台里的区块开关：只更新自己的状态，然后交给 HudManager 重算显隐。</summary>
        private void OnSectionEnabledChanged(HudConsoleSection section, bool enabled)
        {
            switch (section)
            {
                case HudConsoleSection.Account:
                    AccountHudEnabled = enabled;
                    break;
                case HudConsoleSection.Log:
                    LogHudEnabled = enabled;
                    break;
                case HudConsoleSection.Map:
                    MapHudEnabled = enabled;
                    break;
                default:
                    return;
            }

            _logService.Detail("控制台", $"区块 {section} = {enabled}");
            SectionEnabledChanged?.Invoke(section, enabled);
        }

        /// <summary>布局编辑态变化时同步控制台按钮文案。</summary>
        public void SetEditModeState(bool editing) => _window?.SetEditModeState(editing);

        /// <summary>控制台打开时跟随游戏窗口重新居中；隐藏时不用每像素重排。</summary>
        public void UpdatePlacement()
        {
            if (_window == null || !_window.IsOpen) return;
            _window.UpdatePlacement();
        }

        /// <summary>整块收起（切窗口 / 拖动游戏窗口 / 布局编辑）。</summary>
        public void HideImmediate() => _window?.HideImmediate();

        /// <summary>从其他窗口返回游戏：按切换前的快照恢复显示。</summary>
        public void RestoreOpen() => _window?.RestoreOpen();

        /// <summary>关闭窗口并注销前台豁免（必须在统一 HUD 窗口销毁之前调用）。</summary>
        public void Close()
        {
            if (_window == null) return;

            IntPtr hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd != IntPtr.Zero)
                _windowManager.UnregisterForegroundExempt(hwnd);

            _window.Close();
            _window = null;
        }

        private void SyncState()
            => _window?.SyncState(AccountHudEnabled, LogHudEnabled, MapHudEnabled,
                _isEditMode(), _currentRadarSize());
    }
}
