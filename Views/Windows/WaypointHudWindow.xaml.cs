using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Hud;
using NG_bear.core.Map;
using NG_bear.core.Platform;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using static NG_bear.core.Platform.NativeMethods;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

using NG_bear.Views.Assets;
using NG_bear.Views.Hud;

namespace NG_bear.Views.Windows
{
    /// <summary>
    /// 独立的标点 HUD 窗口。
    ///
    /// 它不再挂在地图 HUD 的 Canvas 上，而是一个真正的顶层透明窗口：
    ///   - 位置锁定在地图面板正下方，随地图面板移动 / 缩放、游戏窗口移动；
    ///   - 按 Alt+V 唤出并固定，固定时把鼠标焦点移到 HUD 上（激活窗口 + 必要时移动光标）；
    ///   - 列表是独立窗口里的普通 ListBox，可以直接点击选中；
    ///   - 数据直接来自 WaypointService（读取 waypoints.json，文件变化自动刷新）。
    /// </summary>
    public partial class WaypointHudWindow : Window
    {
        // Alt+V 组合键：轮询式全局热键（游戏窗口拥有前台焦点，收不到普通按键事件）。
        // 用组合键而不是单字母：单字母和输入法 / 游戏按键完全无法可靠区分
        private readonly IWindowManager _windowManager;
        private readonly WaypointService _waypointService;
        private readonly WaypointPathService _pathService;
        private readonly HotkeyService _hotkeyService;
        private readonly NotificationService _notificationService;
        private IDisposable? _hotkey;
        private bool _closed;

        private MapViewModel? _viewModel;
        private MapHudView? _mapHud;
        private MapHudView? _subscribedMapHud;

        private bool _visible;
        private bool _pinned;
        private List<Waypoint> _base = new();

        private Guid? _recordingWaypointId;
        private Guid? _trackingWaypointId;
        private bool _arrivalNotified;
        private readonly List<WaypointPathPoint> _recordingPoints = new();
        private int _lastRecordX, _lastRecordY, _lastRecordZ;
        private bool _hasRecordPoint;

        private string _lastWorldName = "";

        private int _animVersion;
        private int _lastPlacementX = int.MinValue;
        private int _lastPlacementY = int.MinValue;

        /// <summary>
        /// V 键是否允许响应（游戏在前台，或前台是本程序的 HUD）。
        /// 由 HudManager 设置：主界面 / 别的程序在前台时不响应。
        /// </summary>
        public Func<bool>? CanHandleHotkey { get; set; }

        public WaypointHudWindow(
            IWindowManager windowManager,
            WaypointService waypointService,
            WaypointPathService pathService,
            HotkeyService hotkeyService,
            NotificationService notificationService)
        {
            InitializeComponent();

            _windowManager = windowManager;
            _waypointService = waypointService;
            _pathService = pathService;
            _hotkeyService = hotkeyService;
            _notificationService = notificationService;
            _waypointService.Changed += OnWaypointDataChanged;

            // 热键不依赖窗口是否可见：窗口创建后就开始监听（默认 Alt+V），修改后立即重新注册
            RegisterHotkey();
            HotkeySettings.Changed += OnHotkeySettingsChanged;
        }

        private void RegisterHotkey()
        {
            // 配置变更通过 Dispatcher.BeginInvoke 投递，窗口关闭后才执行时不能再注册
            if (_closed) return;

            _hotkey?.Dispose();
            _hotkey = _hotkeyService.Register(
                HotkeySettings.Get(HotkeyAction.WaypointHud),
                TogglePinned,
                () => CanHandleHotkey?.Invoke() != false && !IsTextInputFocused());
        }

        private void OnHotkeySettingsChanged()
        {
            Dispatcher.BeginInvoke(new System.Action(() =>
            {
                RegisterHotkey();
                UpdateTitle();
            }));
        }

        /// <summary>
        /// 首次显示前先 Show 一次拿到 HWND，摆到地图下方后再隐藏。
        /// 窗口句柄必须先存在，HudManager 才能设置工具窗口样式并登记前台豁免。
        /// </summary>
        public void InitializeHidden()
        {
            // 面板里没有任何输入框，不需要输入法。
            // 面板被激活后如果还挂着中文输入法，按键可能被 IME 先拦下去，
            // 关掉它，Alt+V 收起面板时不会被输入法干扰
            InputMethod.SetIsInputMethodEnabled(this, false);

            if (!IsVisible) Show();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetNoActivate(hwnd, true);
                _windowManager.SetClickThrough(hwnd, true);
            }

            UpdatePlacement();
            HideImmediate();
        }

        /// <summary>绑定当前前台实例的地图数据（多开切换时调用）</summary>
        public void Attach(MapViewModel viewModel, MapHudView mapHud)
        {
            SaveRecordingIfAny();
            ResetState();

            if (_viewModel != null)
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            if (_subscribedMapHud != null)
                _subscribedMapHud.MapPanelLayoutChanged -= UpdatePlacement;

            _viewModel = viewModel;
            _mapHud = mapHud;
            _subscribedMapHud = mapHud;

            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            mapHud.MapPanelLayoutChanged += UpdatePlacement;

            _lastWorldName = _viewModel.WorldName;
            UpdatePlacement();
        }

        /// <summary>HudManager 在游戏窗口移动 / 地图面板变化后调用，保持面板贴在地图下方</summary>
        public void UpdatePlacement()
        {
            if (_mapHud == null) return;

            Rect bounds = _mapHud.GetMapPanelScreenRectPhysical();
            if (bounds.IsEmpty) return;

            double panelWidth = _mapHud.MapPanelWidth;
            if (panelWidth > 1 && Math.Abs(Width - panelWidth) > 0.5)
                Width = panelWidth;

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            double scaleY = VisualTreeHelper.GetDpi(_mapHud).DpiScaleY;
            int gap = (int)Math.Round(6 * scaleY);

            int x = (int)Math.Round(bounds.X);
            int y = (int)Math.Round(bounds.Y + bounds.Height) + gap;

            if (x == _lastPlacementX && y == _lastPlacementY) return;
            _lastPlacementX = x;
            _lastPlacementY = y;

            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        /// <summary>标点面板当前是否处于固定显示状态（切窗口时用来存快照）</summary>
        public bool IsOpen => _visible && _pinned;

        /// <summary>
        /// 从其他窗口返回游戏时，按切换前的快照重新固定显示。
        /// 前提是地图面板已经恢复可见，否则没有可贴靠的位置。
        /// </summary>
        public void RestoreOpen()
        {
            if (!CanShow()) return;

            HideImmediate();
            _pinned = true;
            _base = GetWorldWaypoints();
            BuildRows();
            // 恢复时不抢前台、不移动光标：用户刚切回游戏，焦点必须留在游戏上
            OpenWindow(activate: false);
        }

        /// <summary>立即收起（游戏不在前台 / 地图隐藏 / 切换实例时用）</summary>
        public void HideImmediate()
        {
            _animVersion++;
            _visible = false;
            _pinned = false;

            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            if (IsVisible) Hide();

            RestoreNoActivate();
        }

        /// <summary>
        /// 地图 / 坐标暂时不可用时收起；录制或追踪正在跑就保持固定，
        /// 避免一次识别抖动把正在用的功能窗口收走。
        /// </summary>
        public void HideIfIdle()
        {
            if (_recordingWaypointId != null || _trackingWaypointId != null) return;
            HideImmediate();
        }

        private static bool IsTextInputFocused()
        {
            // Keyboard.FocusedElement 是「应用级」焦点：窗口切走以后它仍然停在
            // 主界面 / 账号弹窗里的输入框上。如果只判断「有某个 WPF 窗口处于激活」，
            // 标点面板一打开就会误当成正在打字，V 连按被直接丢掉
            // （用户得先用鼠标点一下面板，焦点换到列表上，V 才恢复）。
            // 所以这里必须确认：焦点元素自己所在的窗口，就是当前激活的那个窗口
            if (Keyboard.FocusedElement is not TextBoxBase focused) return false;

            Window? owner = Window.GetWindow(focused);
            return owner != null && owner.IsActive;
        }

        /// <summary>V：没显示 → 固定并显示当前世界全部；已固定 → 收起（录制/追踪运行中不收起）</summary>
        private void TogglePinned()
        {
            if (!_visible || !_pinned)
            {
                if (!CanShow()) return;

                _pinned = true;
                _base = GetWorldWaypoints();
                BuildRows();
                OpenWindow();
                return;
            }

            // 录制 / 追踪在跑的时候 Alt+V 不收起窗口，但要和首次唤出保持同一种交互：
            // 把前台和鼠标重新交给 HUD。否则从游戏里按热键只会「没反应」，
            // 还得先按游戏自己的 F1 释放指针才能操作面板
            if (_recordingWaypointId != null || _trackingWaypointId != null)
            {
                ActivateForInteraction();
                return;
            }

            HideAnimated();
        }

        private bool CanShow()
        {
            return _mapHud != null
                && _mapHud.Visibility == Visibility.Visible
                && _mapHud.MapPanelWidth > 1;
        }

        // ===== 数据 =====

        private List<Waypoint> GetWorldWaypoints()
        {
            string world = _viewModel?.WorldName ?? "";
            if (string.IsNullOrEmpty(world)) world = _lastWorldName;

            // 世界还没识别出来时列出文件里的全部标点
            return _waypointService.GetByOcrWorld(world, _viewModel?.WorldNumber ?? 0);
        }

        private void BuildRows()
        {
            Guid? selectedId = (WaypointHudList.SelectedItem as WaypointHudItem)?.WaypointId;

            IEnumerable<Waypoint> source = _base;
            if (_recordingWaypointId != null || _trackingWaypointId != null)
            {
                source = source.Where(w =>
                    w.Id == _recordingWaypointId || w.Id == _trackingWaypointId);
            }

            bool hasPlayer = _viewModel?.HasData == true;
            int playerX = _viewModel?.PlayerX ?? 0;
            int playerY = _viewModel?.PlayerY ?? 0;

            // 按距离从近到远排；还没拿到坐标时保持文件里的原始顺序
            if (hasPlayer)
            {
                source = source.OrderBy(w => WaypointDistance.SquaredTo(w.X, w.Y, playerX, playerY));
            }

            var rows = source.Select(w =>
            {
                bool isImage = WaypointIcons.IsImageIcon(w.Icon);
                return new WaypointHudItem
                {
                    WaypointId = w.Id,
                    X = w.X,
                    Y = w.Y,
                    Name = w.Name,
                    IconText = isImage ? "" : w.Icon,
                    IconImage = isImage ? WaypointIcons.LoadImage(w.Icon) : null,
                    Status = BuildWaypointStatus(w.Id),
                    Distance = hasPlayer ? WaypointDistance.Format(w.X, w.Y, playerX, playerY) : "",
                    Bearing = hasPlayer ? WaypointDistance.FormatBearing(w.X, w.Y, playerX, playerY) : ""
                };
            }).ToList();

            WaypointHudList.ItemsSource = rows;
            EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (selectedId.HasValue)
            {
                WaypointHudList.SelectedItem =
                    rows.FirstOrDefault(r => r.WaypointId == selectedId.Value);
            }

            UpdateWaypointButtons();
        }

        private string BuildWaypointStatus(Guid waypointId)
        {
            var parts = new List<string>(2);
            if (_recordingWaypointId == waypointId) parts.Add("路径录制中");
            if (_trackingWaypointId == waypointId) parts.Add("标点指引中");
            return string.Join(" · ", parts);
        }

        private void UpdateWaypointHudDistances()
        {
            if (!_visible) return;
            if (WaypointHudList.ItemsSource is not IEnumerable<WaypointHudItem> items) return;
            if (_viewModel?.HasData != true) return;

            int playerX = _viewModel.PlayerX;
            int playerY = _viewModel.PlayerY;

            foreach (WaypointHudItem item in items)
            {
                item.Distance = WaypointDistance.Format(item.X, item.Y, playerX, playerY);
                item.Bearing = WaypointDistance.FormatBearing(item.X, item.Y, playerX, playerY);
            }

            // 指引目标进入到达半径时提醒一次；离开后重新武装
            if (_trackingWaypointId is Guid trackedId)
            {
                WaypointHudItem? tracked = items.FirstOrDefault(i => i.WaypointId == trackedId);
                if (tracked != null)
                {
                    double squared = WaypointDistance.SquaredTo(tracked.X, tracked.Y, playerX, playerY);
                    const double arrivalRadius = 5;
                    if (squared <= arrivalRadius * arrivalRadius)
                    {
                        if (!_arrivalNotified)
                        {
                            _arrivalNotified = true;
                            // 到达提示统一走主 HUD 顶部的提示 HUD，不再在地图面板里单独画
                            _notificationService.Show($"已到达：{tracked.Name}");
                        }
                    }
                    else if (squared > arrivalRadius * arrivalRadius * 4)
                    {
                        _arrivalNotified = false;
                    }
                }
            }
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_viewModel == null) return;

            if (e.PropertyName == nameof(MapViewModel.WorldName))
            {
                OnWorldChanged();
            }
            else if (e.PropertyName == nameof(MapViewModel.PlayerX)
                  || e.PropertyName == nameof(MapViewModel.PlayerY)
                  || e.PropertyName == nameof(MapViewModel.PlayerZ))
            {
                // 不能监听 PlayerUiX：视口跟着玩家走，正常移动时它在画布上恒等于中心，
                // 不会触发变化；真实坐标才会随移动变
                CaptureRecordingPoint();
                UpdateWaypointHudDistances();
            }
        }

        private void OnWorldChanged()
        {
            if (_viewModel == null) return;

            string world = _viewModel.WorldName;
            if (string.IsNullOrEmpty(world)) return;   // 识别偶尔空一帧，沿用旧世界
            if (world == _lastWorldName) return;

            _lastWorldName = world;
            _arrivalNotified = false;

            // 录制跨世界没有意义：直接落盘并停止
            if (_recordingWaypointId != null)
            {
                SaveRecordingIfAny();
                _recordingWaypointId = null;
                _recordingPoints.Clear();
                _hasRecordPoint = false;
            }

            // 进入新世界后的标点列表由本窗口在固定后自行刷新，
            // 雷达 HUD 不再弹出「最近标点」预览
            if (_pinned && _visible)
            {
                _base = GetWorldWaypoints();
                BuildRows();
                UpdatePlacement();
            }
        }

        /// <summary>主界面增删改 / 外部改 JSON：同步列表、动作状态和地图追踪标记</summary>
        private void OnWaypointDataChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                List<Waypoint> all = _waypointService.GetAll();

                if (_recordingWaypointId is Guid recordingId &&
                    all.All(w => w.Id != recordingId))
                {
                    _recordingWaypointId = null;
                    _recordingPoints.Clear();
                    _hasRecordPoint = false;
                }

                if (_trackingWaypointId is Guid trackingId &&
                    all.All(w => w.Id != trackingId))
                {
                    _trackingWaypointId = null;
                    _arrivalNotified = false;
                    _mapHud?.SetTrackingWaypoint(null);
                }

                if (!_visible) return;

                _base = _pinned
                    ? GetWorldWaypoints()
                    : _base.Where(w => all.Any(x => x.Id == w.Id)).ToList();

                BuildRows();
            }));
        }

        // ===== 选择 / 按钮 =====

        private void OnWaypointHudSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateWaypointButtons();
        }

        private void UpdateWaypointButtons()
        {
            bool hasSelection = WaypointHudList.SelectedItem is WaypointHudItem;

            RecordButton.Content = _recordingWaypointId != null ? "停止录制" : "录制路径";
            RecordButton.IsEnabled = _recordingWaypointId != null || hasSelection;

            TrackButton.Content = _trackingWaypointId != null ? "停止指引" : "指引";
            TrackButton.IsEnabled = _trackingWaypointId != null || hasSelection;
        }

        // ===== 录制路径 =====

        private void OnRecordClick(object sender, RoutedEventArgs e)
        {
            if (_recordingWaypointId != null)
            {
                SaveRecordingIfAny();
                _recordingWaypointId = null;
                BuildRows();
                return;
            }

            if (WaypointHudList.SelectedItem is not WaypointHudItem row) return;

            _recordingWaypointId = row.WaypointId;
            _recordingPoints.Clear();
            _hasRecordPoint = false;
            CaptureRecordingPoint(force: true);

            BuildRows();
        }

        /// <summary>坐标每变一次记一个点；没动就不重复记</summary>
        private void CaptureRecordingPoint(bool force = false)
        {
            if (_recordingWaypointId == null || _viewModel == null) return;

            int x = _viewModel.PlayerX;
            int y = _viewModel.PlayerY;
            int z = _viewModel.PlayerZ;

            if (!force && _hasRecordPoint &&
                x == _lastRecordX && y == _lastRecordY && z == _lastRecordZ)
            {
                return;
            }

            _lastRecordX = x;
            _lastRecordY = y;
            _lastRecordZ = z;
            _hasRecordPoint = true;

            _recordingPoints.Add(new WaypointPathPoint { X = x, Y = y, Z = z });
        }

        /// <summary>停止录制 / HUD 关闭时把路径落盘（点少于 2 个时由 WaypointPathService 视为清除）</summary>
        private void SaveRecordingIfAny()
        {
            if (_recordingWaypointId is not Guid id) return;

            _pathService.SavePath(id, _recordingPoints);
            _recordingPoints.Clear();
            _hasRecordPoint = false;
        }

        // ===== 追踪 =====

        private void OnTrackClick(object sender, RoutedEventArgs e)
        {
            if (_trackingWaypointId != null)
            {
                _trackingWaypointId = null;
                _arrivalNotified = false;
                _mapHud?.SetTrackingWaypoint(null);
                BuildRows();
                return;
            }

            if (WaypointHudList.SelectedItem is not WaypointHudItem row) return;

            _trackingWaypointId = row.WaypointId;
            _arrivalNotified = false;
            _mapHud?.SetTrackingWaypoint(row.WaypointId);
            BuildRows();
        }

        // ===== 窗口显隐 / 定位 =====

        private void OpenWindow(bool activate = true)
        {
            _animVersion++;
            _visible = true;

            UpdateTitle();
            UpdatePlacement();

            if (!IsVisible) Show();
            UpdatePlacement();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                // Alt+V 唤出的是可交互状态：关掉穿透、允许激活，列表和按钮才能直接点
                _windowManager.SetClickThrough(hwnd, false);
                _windowManager.SetNoActivate(hwnd, false);
            }

            if (activate) ActivateForInteraction();

            BeginAnimation(OpacityProperty,
                new DoubleAnimation(Opacity, 1, TimeSpan.FromMilliseconds(160)));
        }

        private void HideAnimated()
        {
            _pinned = false;

            if (!_visible)
            {
                HideImmediate();
                return;
            }

            _visible = false;
            int version = ++_animVersion;

            var close = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(140));
            close.Completed += (_, _) =>
            {
                // 收起动画跑到一半又被 V 打开：这次 Completed 作废
                if (version != _animVersion) return;

                BeginAnimation(OpacityProperty, null);
                Opacity = 0;
                if (IsVisible) Hide();
                RestoreNoActivate();
            };

            BeginAnimation(OpacityProperty, close);
        }

        private void UpdateTitle()
        {
            string world = _viewModel?.WorldName ?? "";
            string hotkey = HotkeySettings.Describe(HotkeyAction.WaypointHud);
            string suffix = _pinned ? $"（{hotkey} 收起）" : $"（{hotkey} 固定）";
            WaypointHudTitle.Text = string.IsNullOrEmpty(world)
                ? $"标点{suffix}"
                : $"{world} · 标点{suffix}";
        }

        /// <summary>固定后激活窗口，并把鼠标移进 HUD，保证列表和按钮立即可点</summary>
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
            MoveCursorIntoWindow(hwnd);
        }

        /// <summary>鼠标不在 HUD 上时移进来；已经在上面就不动，避免每次都拽走鼠标</summary>
        private void MoveCursorIntoWindow(IntPtr hwnd)
        {
            if (!GetWindowRectNative(hwnd, out RECT rect)) return;
            if (rect.Right <= rect.Left || rect.Bottom <= rect.Top) return;

            if (GetCursorPos(out POINT cursor))
            {
                bool inside = cursor.X >= rect.Left && cursor.X <= rect.Right
                           && cursor.Y >= rect.Top && cursor.Y <= rect.Bottom;
                if (inside) return;
            }

            int x = (rect.Left + rect.Right) / 2;
            int y = Math.Min(rect.Bottom - 12, rect.Top + 60);
            SetCursorPos(x, y);
        }

        private void RestoreNoActivate()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                _windowManager.SetNoActivate(hwnd, true);
        }

        private void ResetState()
        {
            HideImmediate();

            _base.Clear();
            WaypointHudList.ItemsSource = null;
            EmptyHint.Visibility = Visibility.Collapsed;

            _recordingWaypointId = null;
            _trackingWaypointId = null;
            _recordingPoints.Clear();
            _hasRecordPoint = false;

            _mapHud?.SetTrackingWaypoint(null);
            UpdateWaypointButtons();
        }

        protected override void OnClosed(EventArgs e)
        {
            _closed = true;
            SaveRecordingIfAny();

            // 防止静态事件把已关闭窗口留住，并在重建窗口后重复注册热键
            HotkeySettings.Changed -= OnHotkeySettingsChanged;

            _hotkey?.Dispose();
            _hotkey = null;

            _waypointService.Changed -= OnWaypointDataChanged;

            if (_viewModel != null)
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            if (_subscribedMapHud != null)
                _subscribedMapHud.MapPanelLayoutChanged -= UpdatePlacement;

            base.OnClosed(e);
        }
    }
}
