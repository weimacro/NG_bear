using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Map;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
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
    ///   - 按 V 唤出并固定，固定时把鼠标焦点移到 HUD 上（激活窗口 + 必要时移动光标）；
    ///   - 进入非主世界时仍会弹出附近标点预览（10 秒后自动收起）；
    ///   - 列表是独立窗口里的普通 ListBox，可以直接点击选中；
    ///   - 数据直接来自 WaypointService（读取 waypoints.json，文件变化自动刷新）。
    /// </summary>
    public partial class WaypointHudWindow : Window
    {
        // V 键：轮询式全局热键（游戏窗口拥有前台焦点，收不到普通按键事件）
        private const int Vk_V = 0x56;
        private const int HotkeyPollMs = 100;

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint point);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        private readonly IWindowManager _windowManager;
        private readonly WaypointService _waypointService;
        private readonly WaypointPathService _pathService;

        private MapViewModel? _viewModel;
        private MapHudView? _mapHud;
        private MapHudView? _subscribedMapHud;

        private DispatcherTimer? _vKeyTimer;
        private bool _vKeyDown;

        private bool _visible;
        private bool _pinned;
        private List<Waypoint> _base = new();

        private Guid? _recordingWaypointId;
        private Guid? _trackingWaypointId;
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
            WaypointPathService pathService)
        {
            InitializeComponent();

            _windowManager = windowManager;
            _waypointService = waypointService;
            _pathService = pathService;
            _waypointService.Changed += OnWaypointDataChanged;

            // 热键轮询不依赖窗口是否可见：窗口创建后就开始监听 V
            StartHotkeyWatcher();
        }

        /// <summary>
        /// 首次显示前先 Show 一次拿到 HWND，摆到地图下方后再隐藏。
        /// 窗口句柄必须先存在，HudManager 才能设置工具窗口样式并登记前台豁免。
        /// </summary>
        public void InitializeHidden()
        {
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
                SwpNoSize | SwpNoZOrder | SwpNoActivate);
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

        // ===== V 键 =====

        private void StartHotkeyWatcher()
        {
            if (_vKeyTimer != null) return;

            _vKeyTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(HotkeyPollMs)
            };
            _vKeyTimer.Tick += (_, _) => PollVKey();
            _vKeyTimer.Start();
        }

        private void StopHotkeyWatcher()
        {
            if (_vKeyTimer == null) return;

            _vKeyTimer.Stop();
            _vKeyTimer = null;
        }

        private void PollVKey()
        {
            bool down = (GetAsyncKeyState(Vk_V) & 0x8000) != 0;
            bool pressed = down && !_vKeyDown;
            _vKeyDown = down;

            if (!pressed) return;
            if (CanHandleHotkey?.Invoke() == false) return;

            // 在程序内的输入框里打 v（比如写标点名）不应该触发
            if (IsTextInputFocused()) return;

            TogglePinned();
        }

        private static bool IsTextInputFocused()
        {
            if (Application.Current == null) return false;

            foreach (Window window in Application.Current.Windows)
            {
                if (window.IsActive && Keyboard.FocusedElement is TextBoxBase)
                    return true;
            }

            return false;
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

            // 功能正在跑的时候 V 不收起窗口，先停止录制 / 追踪再按 V
            if (_recordingWaypointId != null || _trackingWaypointId != null) return;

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

            // 世界还没识别出来时直接列出文件里的全部标点
            if (string.IsNullOrEmpty(world))
            {
                return _waypointService.GetAll()
                    .OrderBy(w => w.WorldName)
                    .ThenBy(w => w.Order)
                    .ToList();
            }

            var matched = _waypointService.GetByWorld(world, _viewModel?.WorldNumber ?? 0);

            // 地图标题 OCR 出的编号和标点保存时选的编号对不上，严格匹配会是空的；
            // 这时退化为「该世界全部标点」，保证按 V 一定有内容。
            // 主世界仍按频道严格匹配，避免把所有频道混在一起。
            if (matched.Count == 0 && world != MapWorlds.MainWorldName)
            {
                matched = _waypointService.GetAll()
                    .Where(w => w.WorldName == world)
                    .OrderBy(w => w.Order)
                    .ToList();
            }

            return matched;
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
                    Distance = hasPlayer ? WaypointDistance.Format(w.X, w.Y, playerX, playerY) : ""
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
            if (_trackingWaypointId == waypointId) parts.Add("标点追踪中");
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
                item.Distance = WaypointDistance.Format(item.X, item.Y, playerX, playerY);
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

            // 录制跨世界没有意义：直接落盘并停止
            if (_recordingWaypointId != null)
            {
                SaveRecordingIfAny();
                _recordingWaypointId = null;
                _recordingPoints.Clear();
                _hasRecordPoint = false;
            }

            // 进入新世界后的「最近标点」预览由地图 HUD 负责，
            // 本窗口只在按 V 固定后跟着世界刷新列表
            if (_pinned && _visible)
            {
                _base = GetWorldWaypoints();
                BuildRows();
                UpdatePlacement();

                // 本窗口就贴在预览的位置上，地图 HUD 刚弹出的预览会让位
                _mapHud?.HideWaypointPreview();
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

            TrackButton.Content = _trackingWaypointId != null ? "停止追踪" : "追踪";
            TrackButton.IsEnabled = _trackingWaypointId != null || hasSelection;

            // 导航是预留功能，没有反馈
            NavigateButton.IsEnabled = hasSelection;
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

        /// <summary>停止录制 / HUD 关闭时把路径落盘（点太少不保存）</summary>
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
                _mapHud?.SetTrackingWaypoint(null);
                BuildRows();
                return;
            }

            if (WaypointHudList.SelectedItem is not WaypointHudItem row) return;

            _trackingWaypointId = row.WaypointId;
            _mapHud?.SetTrackingWaypoint(row.WaypointId);
            BuildRows();
        }

        private void OnNavigateClick(object sender, RoutedEventArgs e)
        {
            // 预留按钮：暂时不做任何事
        }

        // ===== 窗口显隐 / 定位 =====

        private void OpenWindow()
        {
            _animVersion++;
            _visible = true;

            // 地图 HUD 下方的「最近标点」预览和本窗口位置重合，先收掉
            _mapHud?.HideWaypointPreview();

            UpdateTitle();
            UpdatePlacement();

            if (!IsVisible) Show();
            UpdatePlacement();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                // V 唤出的是可交互状态：关掉穿透、允许激活，列表和按钮才能直接点
                _windowManager.SetClickThrough(hwnd, false);
                _windowManager.SetNoActivate(hwnd, false);
            }

            ActivateForInteraction();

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
            string suffix = _pinned ? "（V 收起）" : "（V 固定）";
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
            if (!GetWindowRect(hwnd, out NativeRect rect)) return;
            if (rect.Right <= rect.Left || rect.Bottom <= rect.Top) return;

            if (GetCursorPos(out NativePoint cursor))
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
            SaveRecordingIfAny();
            StopHotkeyWatcher();

            _waypointService.Changed -= OnWaypointDataChanged;

            if (_viewModel != null)
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            if (_subscribedMapHud != null)
                _subscribedMapHud.MapPanelLayoutChanged -= UpdatePlacement;

            base.OnClosed(e);
        }
    }
}
