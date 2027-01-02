using NG_bear.core.Logging;
using NG_bear.core.Fishing;
using NG_bear.core.Hud;
using NG_bear.core.Inventory;
using NG_bear.core.Map;
using NG_bear.core.MultiInstance;
using NG_bear.core.Overlay;
using NG_bear.core.Platform;
using NG_bear.core.Plugins;
using NG_bear.core.Recognition;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using NG_bear.Views.Hud;
using NG_bear.Views.Windows;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NG_bear.core
{
    public class HudManager : IDisposable
    {
        private const string GameProcessName = GameProfile.ProcessName;

        // ===== HUD 布局参数（单位：物理像素，与 Win32 MoveWindow 的坐标系一致）=====

        // 看门狗间隔：WinEventHook 只能监听「已经存在」的窗口，
        // 游戏在辅助启动之后才打开时收不到任何事件，只能靠它兜底发现
        private const int TrackWatchdogIntervalMs = 1000;

        private readonly HudViewModel _viewModel;
        private readonly MapViewModel _mapViewModel;
        private readonly IWindowManager _windowManager;
        private readonly IWindowTarget _windowTarget;
        private readonly ILogService _logService;
        private readonly OverlayLayoutStore _overlayLayoutStore;
        private readonly CoordinatePollingService _coordPolling;
        private readonly PlayerCoordinateCache _playerCoordinateCache;
        private readonly IOcrEngine _ocrEngine;
        private readonly FrameHub _frameHub;
        private readonly HotkeyService _hotkeyService;
        private readonly GameInstanceManager _instanceManager;
        private readonly WaypointService _waypointService;
        private readonly WaypointPathService _waypointPathService;
        private readonly NotificationService _notificationService;
        private readonly CameraViewService _cameraViewService;

        // 游戏高于本程序权限时的提示只弹一次，避免每次重挂窗口都打扰
        private bool _elevationNoticeShown;

        // 钓鱼运行状态：钓鱼时游戏会隐藏快捷栏/聊天按钮，聊天识别变成 Unknown，
        // 日志 HUD 需要据此继续显示（真正打开聊天仍然隐藏）
        private readonly FishingController _fishingController;

        // 登录界面识别：状态机只决定它能否运行，显隐由它自己 50ms 刷新
        private readonly LoginScreenMonitor _loginScreenMonitor;

        // 日志 HUD 的聊天窗口识别：世界内输出开 / 关状态，未知帧保持最后有效状态
        private readonly ChatWindowMonitor _chatWindowMonitor;

        // 窗口跟随（句柄跟踪 / 平移 / 拖动状态）
        private readonly HudWindowFollower _follower;

        // HUD 显示策略（锚点 / 坐标新鲜度 / 聊天窗状态）
        private readonly HudVisibilityPolicy _visibility;

        // 独立标点 HUD 窗口的创建、贴靠、收放
        private readonly WaypointHudCoordinator _waypointHud;

        // 物品识别「识别」浮窗的创建、定位、收放
        private readonly InventoryOverlayCoordinator _inventoryOverlay;

        // 独立的 HUD 控制台（F6 唤出，居中显示，跟随主 HUD 一起收放）
        private readonly HudConsoleCoordinator _consoleCoordinator;

        // 主状态调度：只用于判断坐标等能力能否执行
        private readonly GameStateMachine _gameStateMachine;

        // 当前 HUD 正在展示的地图数据：跟着前台实例切换（无实例时用 DI 里的占位 ViewModel）
        private MapViewModel _activeMap;

        // 唯一的全屏透明 HUD 窗口：账号 HUD 和日志悬浮层都是它根 Canvas 上的 UserControl
        private UnifiedHudWindow? _hudWindow;

        // 统一窗口的鼠标穿透状态（WS_EX_TRANSPARENT）。
        // 账号 HUD 隐藏、日志也不在编辑态时整窗穿透：这样日志面板那块半透明区域
        // 不会挡住游戏点击（alpha>0 的像素在系统层一定会命中窗口）。
        // 账号 HUD 可见 / 日志编辑中时才关掉穿透，让按钮和面板能收到鼠标
        private bool _clickThrough;
        private bool _clickThroughApplied;

        // 统一窗口的显隐状态：切走时整窗瞬时透明（Opacity = 0），
        // 下面挂的账号 / 日志 / 地图 / 标点 HUD 全部跟着一起消失，不需要各自处理
        private bool _hiddenByWindowSwitch;

        // 切换窗口时标点面板是否固定显示：它是独立窗口，主 HUD 的整窗透明带不走它，
        // 所以要单独记一下，返回游戏时按原样重新打开
        private bool _waypointOpenAtSwitch;


        private DispatcherTimer? _trackWatchdog;

        // ===== 地图 HUD 的坐标新鲜度 =====
        private const int MapStaleCheckMs = 250;

        private DispatcherTimer? _mapStaleTimer;

        public HudManager(
            HudViewModel viewModel,
            MapViewModel mapViewModel,
            IWindowManager windowManager,
            IWindowTarget windowTarget,
            ILogService logService,
            OverlayLayoutStore overlayLayoutStore,
            CoordinateRecognizer coordRecognizer,
            IOcrEngine ocrEngine,
            FrameHub frameHub,
            HotkeyService hotkeyService,
            GameInstanceManager instanceManager,
            WaypointService waypointService,
            WaypointPathService waypointPathService,
            GameStateMachine gameStateMachine,
            LoginScreenMonitor loginScreenMonitor,
            ChatWindowMonitor chatWindowMonitor,
            NotificationService notificationService,
            FishingController fishingController,
            InventoryRecognitionService inventoryRecognition,
            PlayerCoordinateCache playerCoordinateCache,
            ScriptEditorViewModel scriptEditor,
            CameraViewService cameraViewService)
        {
            _viewModel = viewModel;
            _mapViewModel = mapViewModel;
            _activeMap = mapViewModel;
            _playerCoordinateCache = playerCoordinateCache;
            _cameraViewService = cameraViewService;
            _cameraViewService.Changed += OnCameraViewChanged;
            _windowManager = windowManager;
            _windowTarget = windowTarget;
            _logService = logService;
            _overlayLayoutStore = overlayLayoutStore;
            _ocrEngine = ocrEngine;
            _frameHub = frameHub;
            _hotkeyService = hotkeyService;
            _instanceManager = instanceManager;
            _waypointService = waypointService;
            _waypointPathService = waypointPathService;
            _gameStateMachine = gameStateMachine;
            _notificationService = notificationService;
            _loginScreenMonitor = loginScreenMonitor;
            _chatWindowMonitor = chatWindowMonitor;
            _fishingController = fishingController;

            // 显隐策略与坐标轮询：策略是纯规则，服务只负责识别与去重
            _visibility = new HudVisibilityPolicy();
            _coordPolling = new CoordinatePollingService(
                coordRecognizer, instanceManager, gameStateMachine, _visibility,
                logService, () => IsLogEditMode);
            _coordPolling.CoordinateUpdated += OnCoordinateUpdated;

            // 三个职责各自独立：跟随只管位置，策略只管显隐结论，标点 HUD 只管那个独立窗口
            _follower = new HudWindowFollower(windowManager, logService, GetHudWindowHandle);
            _waypointHud = new WaypointHudCoordinator(
                windowManager, waypointService, waypointPathService, hotkeyService,
                () => _follower.TrackedHwnd, notificationService);

            // 物品识别的「识别」浮窗：跟随主 HUD 生命周期，由物品识别服务的检测结果驱动显隐
            _inventoryOverlay = new InventoryOverlayCoordinator(
                windowManager, inventoryRecognition, () => _follower.TrackedHwnd, logService);

            // 功能运行提示统一走主 HUD 顶部的 NotificationHud：
            // HUD 未启动时 _hudWindow 为空，这条订阅是无操作，不会抛异常
            _notificationService.Shown += text => _hudWindow?.NotificationHud.Show(text);

            // 控制台协调器：窗口、区块开关、雷达档位请求、布局编辑入口都归它管
            _consoleCoordinator = new HudConsoleCoordinator(
                windowManager, hotkeyService, logService,
                () => TrackedHwnd, () => IsLogEditMode, CurrentRadarSize,
                fishingController, scriptEditor, inventoryRecognition.Tracking);
            _consoleCoordinator.SectionEnabledChanged += OnConsoleSectionEnabledChanged;
            _consoleCoordinator.RadarSizeRequested += OnConsoleRadarSizeRequested;
            _consoleCoordinator.LayoutEditRequested += OnConsoleLayoutEditRequested;

            _follower.Moved += OnHudWindowMoved;
            // 前台切换：立即整窗隐藏 / 按快照恢复，不等状态机重新识别
            _follower.ForegroundChanged += OnForegroundChanged;
            _follower.DragStarted += OnGameWindowMoveStarted;
            _follower.DragEnded += OnGameWindowMoveEnded;
            _follower.DragCancelled += OnGameWindowDragCancelled;

            // 占位地图数据也接上标点服务，HUD 一启动就能画标点
            _mapViewModel.WaypointSource = waypointService;
        }

        /// <summary>当前已被 WinEventHook 跟踪的游戏窗口；句柄变了（游戏重启）要重挂</summary>
        private IntPtr TrackedHwnd => _follower.TrackedHwnd;

        /// <summary>把 HUD 与「当前游戏窗口」同时绑到新句柄上</summary>
        private void TrackGameWindow(IntPtr gameHwnd)
        {
            _follower.Track(gameHwnd);
            _windowTarget.SetTracked(gameHwnd);

            // 游戏窗口挂载 / 断开时记录目标进程权限：热键失效排查需要和本程序权限分开看
            if (gameHwnd == IntPtr.Zero)
            {
                _logService.Detail("权限", "游戏窗口已断开");
                return;
            }

            try
            {
                uint pid = NativeMethods.GetWindowThreadProcessId(gameHwnd, IntPtr.Zero);
                var snapshot = ProcessPermissionInfo.Query((int)pid, GameProcessName);
                _logService.Info("权限", $"已挂载游戏窗口：{ProcessPermissionInfo.Describe(snapshot)}");

                // 权限边界只针对「热键读取」做提示：不强制整个程序管理员启动，
                // 后台输入 / 插件注入是否需要提升由各自模块单独判断
                if (snapshot.Elevated == true
                    && ProcessPermissionInfo.Current().Elevated == false
                    && !_elevationNoticeShown)
                {
                    _elevationNoticeShown = true;
                    _logService.Warning("权限",
                        "游戏以管理员身份运行，助手是普通权限：游戏在前台时 UIPI 可能使 "
                        + "GetAsyncKeyState / 低级键盘钩子读不到按键，F6 / F9 / F12 等热键可能失效；"
                        + "需要热键时可单独以管理员身份重启助手（后台输入 / 插件权限另行判断）");
                    _notificationService.Show(
                        "游戏是管理员权限，助手是普通权限：热键可能受限；需要时请以管理员身份重启助手");
                }
            }
            catch (Exception ex)
            {
                // 诊断失败不能影响 HUD 挂载
                _logService.Warning("权限", $"读取游戏进程权限失败：{ex.Message}");
            }
        }

        private IntPtr GetHudWindowHandle()
            => _hudWindow == null ? IntPtr.Zero : new WindowInteropHelper(_hudWindow).Handle;

        /// <summary>日志悬浮层的布局编辑态是否开启</summary>
        public bool IsLogEditMode { get; private set; }

        /// <summary>辅助是否已经启动（HUD 悬浮层是否存在）</summary>
        public bool IsRunning => _hudWindow != null;

        /// <summary>布局编辑态变化（主界面按钮据此更新文案）</summary>
        public event Action<bool>? LogEditModeChanged;

        /// <summary>
        /// 开关 HUD 布局编辑：开启后悬浮层临时取消鼠标穿透，
        /// 用户可以拖动 / 缩放日志和地图面板，松手即时保存；右键完成。
        /// </summary>
        public void SetLogEditMode(bool enabled)
        {
            if (_hudWindow == null) return;   // 辅助还没启动
            if (IsLogEditMode == enabled) return;

            IsLogEditMode = enabled;

            _hudWindow.LogHud.SetEditMode(enabled);
            _hudWindow.MapHud.SetEditMode(enabled);

            // 编辑提示条：即使所有 HUD 都被关掉，也能靠它右键退出
            _hudWindow.SetEditHintVisible(enabled);

            // 控制台按钮文案跟着切换（从右键「完成调整」退出时也能同步）
            _consoleCoordinator.SetEditModeState(enabled);

            // 调整地图面板时先收起标点 HUD，避免挡在面板下方妨碍拖动
            if (enabled)
            {
                _waypointHud.HideImmediate();
                _inventoryOverlay.HideImmediate();
            }
            else
            {
                _inventoryOverlay.Restore();
            }

            // 编辑时即使前台是自己的主界面也要保持显示
            UpdateHudPositions();

            _logService.Info("HUD", enabled ? "布局编辑：开启（拖动/缩放，右键完成）" : "布局编辑：关闭");
            LogEditModeChanged?.Invoke(enabled);
        }

        /// <summary>是否调整过 HUD 布局（主界面据此显示「重置位置」按钮）</summary>
        public bool HasCustomLayout()
        {
            if (_hudWindow != null)
            {
                return _hudWindow.LogHud.HasCustomLayout
                    || _hudWindow.MapHud.HasCustomLayout;
            }

            // 未启动时直接看持久化的布局
            return _overlayLayoutStore.Get("LogPanel", LogHudView.DefaultLayout) != LogHudView.DefaultLayout
                || _overlayLayoutStore.Get("MapPanel", MapHudView.DefaultLayout) != MapHudView.DefaultLayout;
        }

        /// <summary>把日志 / 地图面板恢复到默认位置（只重置布局，不动其它设置）</summary>
        public void ResetLayout()
        {
            if (IsLogEditMode)
                SetLogEditMode(false);

            if (_hudWindow != null)
            {
                _hudWindow.LogHud.ResetLayout();
                _hudWindow.MapHud.ResetLayout();
                UpdateHudPositions();
                return;
            }

            // 辅助未启动：写回默认布局，下次启动直接使用
            _overlayLayoutStore.Save("LogPanel", LogHudView.DefaultLayout);
            _overlayLayoutStore.Save("MapPanel", MapHudView.DefaultLayout);
        }

        public void Start()
        {
            // 拖拽 / 缩放游戏窗口时让 HUD 隐身，松手再瞬间出现
            _follower.Start();

            // 单帧总线必须先启动：状态机 / 登录识别 / 聊天识别都从这里借帧
            _frameHub.Start();

            // 状态机只维护状态与能力，不向 HUD 或功能模块发布控制事件
            _gameStateMachine.Start();

            // 登录界面识别：HUD 自己拥有，状态机只限制它在非登录状态下不运行
            _loginScreenMonitor.Changed -= OnLoginScreenChanged;
            _loginScreenMonitor.Changed += OnLoginScreenChanged;
            _loginScreenMonitor.Start();

            // 日志 HUD 的聊天识别与状态机分离，只共享主状态门控
            _chatWindowMonitor.Changed -= OnChatWindowChanged;
            _chatWindowMonitor.Changed += OnChatWindowChanged;
            _chatWindowMonitor.Start();

            // 统一 HUD 窗口常驻：账号 HUD 和日志悬浮层都挂在它的根 Canvas 上，
            // 各自的显隐由 UpdateHudPositions 控制。
            // Start 由主界面按钮在 UI 线程调用，WinEventHook 必须装在 UI 线程才收得到回调
            _visibility.MarkCoordinateFound();
            CreateHudWindow();
            UpdateHudPositions();
            StartWatchdog();
            StartMapStaleTimer();

            // 坐标识别：由独立服务轮询，结果通过事件回到 UI 线程更新地图
            _coordPolling.Start();

            // OCR 预热：模型加载约 1.5s，放后台跑，进世界后第一帧坐标识别不用再等这一下
            _ = Task.Run(() => _ocrEngine.WarmUpLine());

            // 多开实例：只有前台实例在扫描，主控台/HUD 只读 ActiveInstance 的数据
            _instanceManager.PropertyChanged -= OnInstanceManagerPropertyChanged;
            _instanceManager.PropertyChanged += OnInstanceManagerPropertyChanged;
            _instanceManager.Start();

            // 主界面增删改标点 / 外部改 JSON 时，HUD 上的标点跟着刷新
            _waypointService.Changed -= OnWaypointDataChanged;
            _waypointService.Changed += OnWaypointDataChanged;

            _logService.Info("HUD", "已启动");
        }

        /// <summary>标点数据变化：通知当前 HUD 正在展示的地图重新拉取</summary>
        private void OnWaypointDataChanged(object? sender, EventArgs e)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(() => _activeMap.RefreshWaypoints()));
                return;
            }

            _activeMap.RefreshWaypoints();
        }

        /// <summary>
        /// 前台实例切换：把唯一的 HUD 地图数据源换成新实例的 MapData。
        /// 切源在 UI 线程完成（实例扫描与前台事件都在 UI 线程）。
        /// </summary>
        private void OnInstanceManagerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(GameInstanceManager.ActiveInstance)) return;

            GameInstance? active = _instanceManager.ActiveInstance;
            _windowTarget.SetActive(active?.Hwnd ?? IntPtr.Zero);
            MapViewModel target = active?.MapData ?? _mapViewModel;
            if (ReferenceEquals(target, _activeMap)) return;

            // 旧窗口的相机朝向不能带到新窗口上
            _activeMap.SetCameraView(null);
            _activeMap = target;
            if (target.WaypointSource == null) target.WaypointSource = _waypointService;
            _hudWindow?.MapHud.AttachViewModel(target);
            ApplyCameraViewToActiveMap();

            // 标点 HUD 跟着换数据源；换源后收起，等用户重新按 Alt+V
            if (_hudWindow != null)
                _waypointHud.Attach(target, _hudWindow.MapHud);

            // 换窗口后坐标去重状态作废：第一帧必须能推到地图上
            _coordPolling.ResetDedupe();
            SyncMapVisibility();

            _logService.Detail("多开", active == null
                ? "前台实例为空，HUD 使用占位地图数据"
                : $"HUD 地图数据切换为 0x{active.Hwnd.ToInt64():X}");
        }

        public void Stop()
        {
            _gameStateMachine.Stop();

            // 先退订再停：停的过程会触发一次结论复位，不通知已经销毁的 HUD
            _loginScreenMonitor.Changed -= OnLoginScreenChanged;
            _loginScreenMonitor.Stop();
            _chatWindowMonitor.Changed -= OnChatWindowChanged;
            _chatWindowMonitor.Stop();

            StopWatchdog();
            _mapStaleTimer?.Stop();
            _mapStaleTimer = null;

            // 识别器都停了之后再停帧总线，避免 hub 先停导致识别器一直空转
            _frameHub.Stop();

            // 多开实例：先退订前台切换，再停止扫描与预览
            _instanceManager.PropertyChanged -= OnInstanceManagerPropertyChanged;
            _instanceManager.Stop();

            _waypointService.Changed -= OnWaypointDataChanged;

            // 坐标轮询再停：OCR 较重，停辅助后不应再占用资源
            _coordPolling.Stop();

            // 先摘钩子再关窗口：否则最后一次位置回调可能落在已经关闭的窗口上
            _follower.Stop();

            CloseHud();

            // 停止后插件视角不再有效，箭头回到移动方向
            _activeMap.SetCameraView(null);

            // 布局编辑态跟着窗口一起收掉，主界面按钮同步复位
            IsLogEditMode = false;
            LogEditModeChanged?.Invoke(false);
            _logService.Info("HUD", "已停止");
        }

        /// <summary>
        /// 创建唯一的 HUD 窗口：账号 HUD 和日志悬浮层都是它根 Canvas 上的 UserControl。
        /// 窗口本身无边框、逐像素透明、置顶、不进任务栏、显示时不抢焦点；
        /// 屏幕位置和尺寸完全由 MoveWindow / ResizeWindow 驱动。
        /// 创建后立刻登记「前台豁免」——点它会让自己成为前台窗口，
        /// 状态机必须把这当成「游戏仍在前台」，否则正在编辑的 HUD 会被自动隐藏。
        /// </summary>
        private void CreateHudWindow()
        {
            if (_hudWindow != null) return;

            _hudWindow = new UnifiedHudWindow(_viewModel, _mapViewModel, _windowManager, _logService,
                _overlayLayoutStore, _waypointService, _notificationService);
            // 显示时不激活：减少「Show 的瞬间抢走游戏前台」的机会
            _hudWindow.ShowActivated = false;
            // 布局编辑模式里右键「完成调整」，日志和地图面板都交给总调度器统一收口
            _hudWindow.LogHud.EditModeExitRequested += () => SetLogEditMode(false);
            _hudWindow.MapHud.EditModeExitRequested += () => SetLogEditMode(false);
            // 所有 HUD 都关掉时，顶部提示条是唯一还能右键的控件
            _hudWindow.EditExitRequested += () => SetLogEditMode(false);

            // 新窗口尺寸未知，先清掉缓存，让下一次跟随一定补一次 Resize
            _follower.ResetSizeCache();

            // WPF 窗口要先有 HWND 才能设置原生窗口样式
            _hudWindow.Show();

            var hwnd = new WindowInteropHelper(_hudWindow).Handle;
            _windowManager.SetHudStyles(hwnd);        // 从 Alt+Tab 列表里去掉
            _windowManager.SetNoActivate(hwnd, true); // 列表模式：点了也不抢游戏焦点
            // 初始两个 HUD 都隐藏：整窗穿透，鼠标全部落到游戏上
            SetWindowClickThrough(true);
            _windowManager.RegisterForegroundExempt(hwnd);

            // 独立的标点 HUD 窗口：和统一 HUD 一起创建，初始隐藏
            _waypointHud.Create(_activeMap, _hudWindow.MapHud);

            // 物品识别的「识别」浮窗：和主 HUD 同一生命周期，初始隐藏
            _inventoryOverlay.Create();

            // 独立的 HUD 控制台：和主 HUD 同一生命周期，初始隐藏
            _consoleCoordinator.Create();

            // 位置 / 尺寸立刻对齐客户区
            _follower.Follow();
            _waypointHud.UpdatePlacement();
            _inventoryOverlay.UpdatePlacement();
            _consoleCoordinator.UpdatePlacement();

            // 两个 HUD 初始都是隐藏的，由 UpdateHudPositions 决定何时出现
            _hudWindow.AccountHud.Transition.ResetToHidden();
            _hudWindow.LogHud.Transition.ResetToHidden();
        }

        /// <summary>控制台区块开关已由协调器更新状态，这里只重算显隐并写日志</summary>
        private void OnConsoleSectionEnabledChanged(HudConsoleSection section, bool enabled)
        {
            UpdateHudPositions();
            _logService.Info("控制台", $"{GetSectionName(section)}：{(enabled ? "显示" : "隐藏")}");
        }

        /// <summary>控制台请求进入/退出布局编辑：先算好前台与遮罩，再切编辑态</summary>
        private void OnConsoleLayoutEditRequested()
        {
            if (!IsLogEditMode)
            {
                _consoleCoordinator.HideImmediate();

                // 收起遮罩后把前台交还游戏，用户可以直接拖动 HUD 面板
                IntPtr gameHwnd = TrackedHwnd;
                if (gameHwnd != IntPtr.Zero)
                    _windowManager.Activate(gameHwnd);
            }

            SetLogEditMode(!IsLogEditMode);
        }
        /// <summary>控制台的雷达尺寸档位</summary>
        private void OnConsoleRadarSizeRequested(RadarSizePreset size)
        {
            if (_hudWindow != null)
            {
                _hudWindow.MapHud.SetRadarSize(size);
            }
            else
            {
                // HUD 还没启动：直接写布局文件，下次启动生效
                double ratio = MapHudView.GetSizeRatio(size);
                OverlayLayout current = _overlayLayoutStore.Get("MapPanel", MapHudView.DefaultLayout);
                double left = Math.Min(current.Left, Math.Max(0, 1 - ratio));
                double top = Math.Min(current.Top, Math.Max(0, 1 - ratio));
                _overlayLayoutStore.Save("MapPanel",
                    new OverlayLayout(left, top, ratio, ratio).Clamp());
            }

            _logService.Info("控制台", $"雷达尺寸：{GetRadarSizeName(size)}");
        }

        private static string GetRadarSizeName(RadarSizePreset size) => size switch
        {
            RadarSizePreset.Small => "小",
            RadarSizePreset.Large => "大",
            _ => "中",
        };

        /// <summary>从持久化布局反推当前雷达档位（仅用于控制台按钮高亮）</summary>
        private RadarSizePreset CurrentRadarSize()
        {
            double width = _overlayLayoutStore.Get("MapPanel", MapHudView.DefaultLayout).Width;
            if (width <= 0.10) return RadarSizePreset.Small;
            if (width >= 0.155) return RadarSizePreset.Large;
            return RadarSizePreset.Medium;
        }

        /// <summary>
        /// 登录界面识别结论变化（识别线程回调）：切到 UI 线程重算一次显隐与按钮锚点。
        /// 用 Send 优先级，登录界面出现 / 消失时按钮立即跟上，不等下一次看门狗。
        /// </summary>
        private void OnLoginScreenChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            if (dispatcher.CheckAccess())
            {
                UpdateHudPositions();
                return;
            }

            dispatcher.BeginInvoke(new Action(UpdateHudPositions), DispatcherPriority.Send);
        }

        /// <summary>聊天窗口有效状态变化：切到 UI 线程立即重算日志显隐。</summary>
        private void OnChatWindowChanged(ChatWindowState state)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            if (dispatcher.CheckAccess())
            {
                UpdateHudPositions();
                return;
            }

            dispatcher.BeginInvoke(new Action(UpdateHudPositions), DispatcherPriority.Send);
        }

        private static string GetSectionName(HudConsoleSection section) => section switch
        {
            HudConsoleSection.Account => "账号 HUD",
            HudConsoleSection.Log => "日志悬浮层",
            HudConsoleSection.Map => "地图 HUD",
            _ => "HUD"
        };

        private void HideHud(string reason)
        {
            if (_hudWindow == null) return;

            var transition = _hudWindow.AccountHud.Transition;
            if (!transition.IsVisible || transition.IsHiding) return;

            // 窗口切换（Alt+Tab / 切到别的窗口）不播动画，直接收起；
            // 登录界面消失这类状态变化才播 300ms 内的收起动画
            bool windowSwitch = !IsGameWindowActive();
            transition.Hide(GetAccountHudEdge(), animated: !windowSwitch);

            // 账号 HUD 已经收起：只有布局编辑需要接管鼠标，其余时候整窗穿透。
            // 标点 HUD 是独立窗口，不受这里的穿透状态影响
            SetWindowClickThrough(!IsLogEditMode);

            // 带上原因：反复点击时如果还闪，日志能直接看出是哪条路径收掉的
            _logService.Info("HUD", $"隐藏（{reason}）");
        }

        private void CloseHud()
        {
            // 控制台先关：先注销前台豁免，再销毁窗口
            _consoleCoordinator.Close();

            // 标点 HUD 引用着地图控件，必须先关，否则 MapHud 销毁后它还在监听
            _waypointHud.Close();

            // 物品识别「识别」浮窗：注销前台豁免并销毁
            _inventoryOverlay.Close();

            if (_hudWindow == null) return;

            // 注销前台豁免：窗口关掉后它的句柄会被复用，留着会让别的窗口意外获得豁免
            var hudHwnd = new WindowInteropHelper(_hudWindow).Handle;
            if (hudHwnd != IntPtr.Zero)
                _windowManager.UnregisterForegroundExempt(hudHwnd);

            _hudWindow.AccountHud.Transition.Cancel();
            _hudWindow.LogHud.Transition.Cancel();
            _hudWindow.Close();
            _hudWindow = null;

            // 窗口没了，尺寸缓存也作废：下次创建时必须重新撑满客户区
            _follower.ResetSizeCache();
            _clickThroughApplied = false;
            _hiddenByWindowSwitch = false;
            _waypointOpenAtSwitch = false;

        }

        /// <summary>
        /// 统一收口 HUD 的位置与显隐，分两层：
        ///   容器层：游戏不在前台 / 最小化 / 关闭时，整块 HUD 瞬间透明，不播任何子控件动画；
        ///   组件层：窗口可见时，日志常显、地图按「有没有坐标」显隐、账号 HUD 按登录态显示。
        /// </summary>
        private void UpdateHudPositions()
        {
            // 前台切换事件到达时立刻刷新实例归属，不必等 2 秒扫描周期；
            // 之后统一以「当前前台实例」为 HUD 的对齐目标，而不是第一个游戏窗口
            _instanceManager.SyncForegroundState();

            // 多开：前台实例优先；没有前台实例时用跟踪窗口 / 按进程名兜底
            _windowTarget.SetActive(_instanceManager.ActiveInstance?.Hwnd ?? IntPtr.Zero);
            var gameHwnd = _windowTarget.Active;

            // 句柄变了（游戏刚启动 / 游戏重启）就重新挂钩子，否则收不到任何位置事件
            if (gameHwnd != TrackedHwnd)
                TrackGameWindow(gameHwnd);

            if (_hudWindow == null) return;

            // ===== 容器层：游戏不活跃 → 整窗秒隐 =====
            // 前台是我们的 HUD（点按钮 / 编辑布局）也算活跃，否则一交互整块就消失
            bool gameForeground = gameHwnd != IntPtr.Zero
                && (_windowManager.IsForeground(gameHwnd) || _windowManager.IsForegroundExempt());

            bool isGameActive = gameHwnd != IntPtr.Zero
                && !_windowManager.IsWindowMinimized(gameHwnd)
                && (gameForeground || IsLogEditMode);

            if (!isGameActive)
            {
                // 透明的同时保持鼠标穿透：顶层窗口不能挡住别的程序
                SetWindowClickThrough(true);

                // 容器层一句话：整窗瞬间透明，下面挂着的账号 / 日志 / 地图 / 标点全部一起消失。
                // 这里不排 Dispatcher、不等状态机，前台事件一到就同步执行
                if (!_follower.IsDragging)
                    HideHudImmediate("游戏不在前台");
                return;
            }

            // 回到活跃：先清掉切窗标记，等所有子 HUD 状态算完、最后由方法末尾统一恢复不透明
            if (!_follower.IsDragging)
            {
                _hiddenByWindowSwitch = false;
                _waypointOpenAtSwitch = false;
            }

            var client = _windowManager.GetClientScreenRect(gameHwnd);
            if (client.Width <= 0 || client.Height <= 0)
            {
                SetWindowClickThrough(true);
                _hudWindow.Opacity = 0;
                return;
            }

            // 位置部分和拖拽跟随共用同一份代码，保证两条路径不会打架
            _follower.Follow(client);

            // 控制台打开时跟着游戏窗口重新居中
            _consoleCoordinator.UpdatePlacement();

            // ===== 组件层：窗口已可见，各 HUD 只管自己的业务 =====
            // 账号 HUD：控制台总开关 + 识别到登录界面，两条都满足才出现。
            // 识别器 50ms 自己刷新，HUD 显隐直接跟随识别结果，不等状态机
            bool accountHudActive = _consoleCoordinator.AccountHudEnabled
                && gameForeground
                && _loginScreenMonitor.IsVisible
                && _loginScreenMonitor.AnchorRect != System.Drawing.Rectangle.Empty;
            // 日志 HUD 直接跟随聊天识别结果（50ms）：聊天打开就隐藏，关闭就显示。
            // 钓鱼期间游戏会隐藏快捷栏/聊天按钮，聊天识别变 Unknown；这时仍显示日志 HUD，
            // 只有真正检测到聊天打开（Open）才隐藏。
            bool logVisible = _visibility.ShouldShowLog(
                _consoleCoordinator.LogHudEnabled,
                _chatWindowMonitor.CurrentState,
                IsLogEditMode,
                _fishingController.IsRunning);

            // 日志和雷达平时都是被动信息层，必须穿透；只有账号 HUD 可见
            // 或布局编辑时才接管鼠标。标点 HUD 是独立窗口，与这里无关。
            SetWindowClickThrough(!(accountHudActive || IsLogEditMode));

            // 日志悬浮层：世界内跟随聊天窗口，非世界内默认显示；编辑时强制显示。
            var logTransition = _hudWindow.LogHud.Transition;
            if (logVisible)
            {
                if (!logTransition.IsVisible || logTransition.IsHiding)
                    logTransition.Show(GetLogOverlayEdge());
            }
            else if (logTransition.IsVisible && !logTransition.IsHiding)
            {
                logTransition.Hide(GetLogOverlayEdge(), animated: true);
            }

            // 地图 HUD：只判断有没有坐标
            SyncMapVisibility();

            // 标点 HUD 贴在地图面板下方；地图没显示时它也一起收起
            // （录制 / 追踪运行中不打断，由 HideIfIdle 判断）
            _waypointHud.SyncVisibility(_hudWindow.MapHud.Visibility == Visibility.Visible);

            var accountTransition = _hudWindow.AccountHud.Transition;
            if (accountHudActive && (!accountTransition.IsVisible || accountTransition.IsHiding))
            {
                // 按钮锚点由登录界面识别器给出（客户区物理像素）
                _hudWindow.AccountHud.SetAnchor(_loginScreenMonitor.AnchorRect);
                accountTransition.Show(GetAccountHudEdge());
                _logService.Info("HUD", "账号 HUD 显示（登录界面可见）");
            }
            else if (!accountHudActive
                     && accountTransition.IsVisible && !accountTransition.IsHiding)
            {
                HideHud(_consoleCoordinator.AccountHudEnabled ? "登录界面不可见" : "控制台关闭账号 HUD");
            }

            // 所有子 HUD 的显隐 / 位置都算好了，最后一步才让主 HUD 变不透明。
            // 顺序反过来会先露出上一帧的内容、再被这里改掉，切回游戏时看起来就是闪一下
            if (!_follower.IsDragging)
                _hudWindow.Opacity = 1;
        }

        /// <summary>
        /// 切换统一窗口的鼠标穿透（WS_EX_TRANSPARENT）。
        /// 账号 HUD 隐藏时整窗穿透：日志面板那块半透明区域在系统层仍然会命中窗口，
        /// 不穿透的话会挡住游戏点击。账号 HUD 可见 / 日志编辑中才关掉穿透。
        /// </summary>
        private void SetWindowClickThrough(bool clickThrough)
        {
            if (_hudWindow == null) return;
            if (_clickThroughApplied && _clickThrough == clickThrough) return;

            var hwnd = new WindowInteropHelper(_hudWindow).Handle;
            if (hwnd == IntPtr.Zero) return;

            _clickThrough = clickThrough;
            _clickThroughApplied = true;
            _windowManager.SetClickThrough(hwnd, clickThrough);
        }

        /// <summary>
        /// 窗口切换的立即隐藏：前台事件一到就同步做完，不排 Dispatcher、不等状态机。
        /// 主 HUD 是唯一容器，整窗一透明，挂在它上面的子 HUD 就一起消失了；
        /// 独立的标点 HUD 窗口也在这里统一收起（它跟随主 HUD 的显隐）。
        /// 隐藏前记录各子 HUD 的显示状态，返回游戏时按这份快照恢复。
        /// </summary>
        private void HideHudImmediate(string reason)
        {
            if (_hudWindow == null) return;
            if (_hiddenByWindowSwitch) return;

            // 只有本来显示着才算「切换」，创建后的初始隐藏不产生快照
            if (_hudWindow.Opacity > 0)
            {
                _waypointOpenAtSwitch = _waypointHud.IsOpen;
            }

            _hiddenByWindowSwitch = true;

            // 容器层：主 HUD 瞬间透明 → 内部所有子 HUD 跟随主 HUD 一起隐藏。
            // 这里故意不折叠子 HUD（尤其不碰地图的 Visibility）：整窗已经透明，
            // 子 HUD 再 Collapsed ↔ Visible 只会让返回时多一次布局 + 大面积重绘，
            // 那张地图就会在回到游戏的瞬间闪一下。保持原状，返回时只需把透明度拨回来
            _hudWindow.Opacity = 0;

            // 透明之后整窗穿透，鼠标全部落到下面的游戏窗口
            SetWindowClickThrough(true);

            // 标点 HUD 是独立窗口，主窗口的透明带不走它，必须显式收起
            _waypointHud.HideImmediate();

            // 物品识别「识别」浮窗同样独立，切换窗口时收起
            _inventoryOverlay.HideImmediate();

            // 控制台同样跟随主 HUD 一起收起（下次按 F6 再唤出）
            _consoleCoordinator.HideImmediate();

            _logService.Info("HUD", $"隐藏（{reason}）");
        }

        /// <summary>
        /// 从其他窗口返回游戏：按快照恢复切换前显示着的 HUD（主 HUD + 标点面板），
        /// 随后交给状态机的最新结论校正。
        /// </summary>
        private void RestoreHudOnReturn()
        {
            if (_hudWindow == null)
            {
                _hiddenByWindowSwitch = false;
                _waypointOpenAtSwitch = false;
                return;
            }

            bool waypointWasOpen = _waypointOpenAtSwitch;
            bool consoleWasOpen = _consoleCoordinator.IsOpen;
            _hiddenByWindowSwitch = false;
            _waypointOpenAtSwitch = false;

            // 后台不跑坐标识别，先重置新鲜度：否则 UpdateHudPositions 会按
            // 「坐标超过 1 秒没更新」把地图收掉，等识别循环第一帧回来再显示 → 一次闪烁
            if (_activeMap.HasData)
                _visibility.MarkCoordinateFound();

            // 定位、子 HUD 显隐一次算完；UpdateHudPositions 在最后一步才把主 HUD 变不透明，
            // 所以不会出现「先露出旧内容、再被改掉」的中间帧
            UpdateHudPositions();

            // 标点面板要等地图面板恢复可见后才能贴靠，放在最后单独恢复
            if (waypointWasOpen)
                _waypointHud.RestoreOpen();

            // 物品识别「识别」浮窗：回到游戏后按当前检测结果重新决定是否显示
            _inventoryOverlay.Restore();

            // 切走前开着的控制台恢复显示，但不抢焦点
            if (consoleWasOpen)
                _consoleCoordinator.RestoreOpen();
        }

        /// <summary>
        /// 前台切换（WinEventHook 回调）：这里直接做显隐，不排 Dispatcher、不等状态机。
        /// 切走 → 立刻整窗隐藏；切回 → 立刻按快照恢复，再由状态机校正。
        /// </summary>
        private void OnForegroundChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(OnForegroundChanged), DispatcherPriority.Send);
                return;
            }

            if (_hudWindow == null) return;

            // 多开：先刷新前台实例归属，避免在 A/B 两个游戏窗口之间切换被当成「切走」
            _instanceManager.SyncForegroundState();

            _windowTarget.SetActive(_instanceManager.ActiveInstance?.Hwnd ?? IntPtr.Zero);
            IntPtr activeHwnd = _instanceManager.ActiveInstance?.Hwnd ?? IntPtr.Zero;
            IntPtr trackedHwnd = _windowTarget.Current;

            bool gameForeground =
                (activeHwnd != IntPtr.Zero && _windowManager.IsForeground(activeHwnd))
                || (trackedHwnd != IntPtr.Zero && _windowManager.IsForeground(trackedHwnd));

            if (gameForeground)
            {
                // 从最小化恢复：前台事件比窗口还原先到，这一刻还是最小化状态，
                // 先保持隐藏，等还原后的位置事件再恢复（见 OnHudWindowMoved）
                IntPtr target = activeHwnd != IntPtr.Zero ? activeHwnd : trackedHwnd;
                if (_windowManager.IsWindowMinimized(target)) return;

                // 回到游戏：切走时保存的快照原样恢复，不等状态机重新识别
                if (_hiddenByWindowSwitch)
                    RestoreHudOnReturn();
                else
                    UpdateHudPositions();
                return;
            }

            // 前台是本程序 HUD（点账号按钮 / 标点面板 / 布局编辑），
            // 或系统切窗口时的瞬时空前台：保持显示
            if (_windowManager.IsForegroundExempt() || IsLogEditMode) return;

            // 真正切到别的程序：立即隐藏
            HideHudImmediate("切换窗口");
        }

        /// <summary>
        /// 统一窗口已经挪到位（HudWindowFollower 的位置回调）：
        /// 地图面板跟着平移了，独立的标点 HUD 也要同步贴到面板下方。
        ///
        /// 这是 WinEventHook 的位置事件回调（OUTOFCONTEXT，投递到安装线程的消息队列，
        /// 所以本来就在 UI 线程上），必须在这一步同步做完、不排 Dispatcher：
        /// 拖动游戏窗口时每个像素都会进来一次，如果先排队再统一重排，
        /// 就得等 WPF 把 Normal 优先级的活（状态机刷日志等）干完，HUD 永远落后游戏一两帧。
        /// </summary>
        private void OnHudWindowMoved(System.Drawing.Rectangle client)
        {
            if (_hudWindow == null) return;

            // 从最小化恢复时前台事件先到（那一刻还是最小化，保持隐藏），
            // 还原后的第一条位置事件在这里补一次快照恢复，不用等 1 秒看门狗
            if (_hiddenByWindowSwitch
                && TrackedHwnd != IntPtr.Zero
                && _windowManager.IsForeground(TrackedHwnd)
                && !_windowManager.IsWindowMinimized(TrackedHwnd))
            {
                RestoreHudOnReturn();
            }

            _waypointHud.UpdatePlacement();
            _inventoryOverlay.UpdatePlacement();
            _consoleCoordinator.UpdatePlacement();
        }

        /// <summary>
        /// 游戏窗口开始被拖动 / 缩放（EVENT_SYSTEM_MOVESIZESTART，UI 线程回调）。
        ///
        /// 拖拽期间整块 HUD 直接透明：用户这时注意力都在拖动上，看不到 HUD，
        /// 也就不会察觉任何跟随的时序抖动；同时彻底跳过位置同步，省掉每帧的 SetWindowPos。
        /// 用 Opacity 而不是 Hide：句柄一直存在，不会引发前台切换，状态机也不会误判。
        /// </summary>
        private void OnGameWindowMoveStarted()
        {
            // 拖动游戏窗口期间地图面板也在动，标点 HUD 先收起，松手后重新按 Alt+V 唤出
            _waypointHud.HideImmediate();
            _inventoryOverlay.HideImmediate();

            if (_hudWindow != null)
                _hudWindow.Opacity = 0;
        }

        /// <summary>
        /// 游戏窗口拖动 / 缩放结束（EVENT_SYSTEM_MOVESIZEEND，UI 线程回调）：
        /// 窗口已经由 HudWindowFollower 瞬间挪到最终位置，这里刷新显隐并恢复透明度，
        /// 用户看到的就是「松手即贴好」。
        /// </summary>
        private void OnGameWindowMoveEnded()
        {
            if (_hudWindow == null) return;

            // 缩放会改变客户区尺寸，显隐（以及鼠标穿透）也跟着刷新一次
            UpdateHudPositions();

            _hudWindow.Opacity = 1;

            // 拖动结束后重新按当前检测结果决定「识别」浮窗是否显示
            _inventoryOverlay.Restore();
        }

        /// <summary>跟踪句柄变化时拖拽状态作废：HUD 不能一直停在透明状态</summary>
        private void OnGameWindowDragCancelled()
        {
            if (_hudWindow != null)
                _hudWindow.Opacity = 1;
            _inventoryOverlay.Restore();
        }

        /// <summary>
        /// 地图 HUD 绑定游戏主界面状态：只有状态机确认处于世界内，且坐标新鲜时才显示。
        /// 登录界面 / 账号 HUD 展开时即使还留着上一次的坐标数据也一律收起。
        /// 布局编辑时同样要求主界面状态（登录界面不显示地图面板）。
        /// 游戏在不在前台由容器层统一处理，这里不再重复判断。
        /// </summary>
        private void SyncMapVisibility()
        {
            if (_hudWindow == null) return;

            // 切窗隐藏期间不动地图的显隐：整窗已经透明，这里再展开 / 收起只会
            // 让返回时的视觉树多一次布局重绘（地图是面积最大的元素，重绘就是闪一下）
            if (_hiddenByWindowSwitch) return;

            // 识别不到坐标超过 1 秒：收起地图，不再把上一帧的画面一直挂着。
            // 只在游戏前台时判：用户把焦点放到 HUD（标点窗口 / 布局编辑）时识别本来就会暂停，
            // 这时候不能把地图收掉，否则一交互地图和标点列表就一起消失
            bool gameForeground = TrackedHwnd != IntPtr.Zero
                && _windowManager.IsForeground(TrackedHwnd);

            // 状态机未确认世界内（登录界面 / 未知）时，旧坐标数据不允许再把地图带出来
            bool inWorld = _gameStateMachine.CurrentState == GameState.InWorld;

            // 布局编辑时不论控制台开关都显示地图面板，编辑结束再按开关状态收起。
            var target = (_consoleCoordinator.MapHudEnabled || IsLogEditMode)
                         && _visibility.ShouldShowMap(
                             inWorld,
                             _activeMap.HasData,
                             gameForeground,
                             IsLogEditMode)
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (_hudWindow.MapHud.Visibility != target)
                _hudWindow.MapHud.Visibility = target;
        }

        /// <summary>
        /// 坐标轮询服务识别到新坐标（识别线程）：切回 UI 线程更新对应实例的地图数据。
        /// 用 BeginInvoke 而不是 Invoke：识别线程不阻塞等待 UI。
        /// </summary>
        private void OnCoordinateUpdated(GameInstance instance, CoordinateResult coordinate)
        {
            // 玩家坐标缓存（仅作箱子身份匹配的辅助证据，不作为身份依据）
            if (coordinate.IsFound)
                _playerCoordinateCache.Update(coordinate.WorldName, coordinate.X, coordinate.Y, coordinate.Z);

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            _ = dispatcher.BeginInvoke(new Action(() =>
            {
                instance.MapData.UpdateCoordinate(
                    coordinate.X, coordinate.Y, coordinate.Z,
                    coordinate.WorldName, coordinate.WorldNumber);

                // 第一帧坐标到手时地图还是隐藏的，这里直接补一次显示
                SyncMapVisibility();
            }));
        }

        /// <summary>
        /// 账号 HUD 的动画：整块 HUD 围绕橙色按钮中心淡入 / 淡出
        /// （缩放原点由 AccountHudView.ApplyLayout 按按钮位置设置）。
        /// 窗口铺满客户区，拿窗口矩形判断贴边会把方向算偏，所以这里固定为 Center。
        /// </summary>
        private static HudEdge GetAccountHudEdge() => HudEdge.Center;

        /// <summary>日志悬浮层的动画方向：面板比例换算成像素后相对游戏客户区的位置</summary>
        private HudEdge GetLogOverlayEdge()
        {
            if (_hudWindow == null) return HudEdge.Center;

            var gameHwnd = _windowTarget.Current;
            if (gameHwnd == IntPtr.Zero) return HudEdge.Center;

            var client = _windowManager.GetClientScreenRect(gameHwnd);
            var layout = _hudWindow.LogHud.GetPanelLayout();
            var panel = new System.Drawing.Rectangle(
                client.X + (int)Math.Round(client.Width * layout.Left),
                client.Y + (int)Math.Round(client.Height * layout.Top),
                (int)Math.Round(client.Width * layout.Width),
                (int)Math.Round(client.Height * layout.Height));

            return HudTransition.Resolve(panel, client);
        }

        /// <summary>
        /// 游戏窗口是否仍处于「活跃」状态（前台，或前台是自己的 HUD，或在调整日志布局）。
        /// 用来区分「窗口切换引起的隐藏」和「登录状态变化引起的隐藏」。
        /// </summary>
        private bool IsGameWindowActive()
        {
            var gameHwnd = _windowTarget.Current;
            if (gameHwnd == IntPtr.Zero) return false;
            if (_windowManager.IsWindowMinimized(gameHwnd)) return false;

            return _windowManager.IsForeground(gameHwnd)
                || _windowManager.IsForegroundExempt()
                || IsLogEditMode;
        }

        /// <summary>
        /// 看门狗：只在「游戏还没跟上 or 不在前台」时走动，用来发现游戏启动、游戏关闭、
        /// 以及切回游戏（这几种情况都没有 LOCATIONCHANGE 事件可听）。
        /// 正常跟随期间它完全空转，不产生轮询开销。
        /// </summary>
        private void StartWatchdog()
        {
            if (_trackWatchdog != null) return;

            _trackWatchdog = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(TrackWatchdogIntervalMs)
            };
            _trackWatchdog.Tick += (s, e) =>
            {
                // HUD 已经显示、游戏也在前台时不走动：这不是「游戏丢了」，位置变化仍由钩子事件推送。
                //
                // 但 HUD 处于透明状态时必须继续轮询。从最小化恢复时，
                // EVENT_SYSTEM_FOREGROUND 比窗口还原先到：那一刻 IsIconic 还是 true，
                // 这一轮会被判成「不活跃」→ Opacity=0；之后的还原只产生位置事件，
                // 而位置回调不做显隐判定，前台又一直成立导致这里不再走动，
                // 结果就是 HUD 永远回不来。把「HUD 是否已显示」也纳入条件即可兜住这种情况
                bool hudInvisible = _hudWindow == null || _hudWindow.Opacity <= 0;

                if (hudInvisible
                    || TrackedHwnd == IntPtr.Zero
                    || (!_windowManager.IsForeground(TrackedHwnd) && !_windowManager.IsForegroundExempt()))
                    UpdateHudPositions();
            };
            _trackWatchdog.Start();
        }

        private void StopWatchdog()
        {
            if (_trackWatchdog == null) return;

            _trackWatchdog.Stop();
            _trackWatchdog = null;
        }

        /// <summary>
        /// 坐标新鲜度定时器：识别不到坐标满 1 秒就收起地图 HUD（连同下方标点窗口），
        /// 恢复识别后重新显示。显隐统一由 SyncMapVisibility 按时间戳判断。
        /// </summary>
        private void StartMapStaleTimer()
        {
            if (_mapStaleTimer != null) return;

            _mapStaleTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(MapStaleCheckMs)
            };
            _mapStaleTimer.Tick += (s, e) =>
            {
                if (_hudWindow == null) return;

                // 相机插件样本可能已经过期（插件停止 / 游戏退出），这里同步一次回退状态
                ApplyCameraViewToActiveMap();

                SyncMapVisibility();
                _waypointHud.SyncVisibility(_hudWindow.MapHud.Visibility == Visibility.Visible);
            };
            _mapStaleTimer.Start();
        }

        /// <summary>插件推来新的相机视角：切回 UI 线程刷新当前地图数据源。</summary>
        private void OnCameraViewChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            if (dispatcher.CheckAccess())
            {
                ApplyCameraViewToActiveMap();
                return;
            }

            dispatcher.BeginInvoke(new Action(ApplyCameraViewToActiveMap), DispatcherPriority.Background);
        }

        /// <summary>
        /// 把插件相机朝向应用到当前前台实例的地图数据。
        /// 插件没装 / 没注入 / 数据过期时传 null，地图箭头自动回退到坐标差分方向。
        /// </summary>
        private void ApplyCameraViewToActiveMap()
        {
            long now = Environment.TickCount64;
            IntPtr hwnd = _instanceManager.ActiveInstance?.Hwnd ?? TrackedHwnd;
            int pid = 0;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
                pid = (int)processId;
            }

            double? yaw = null;
            if (pid > 0 && _cameraViewService.TryGet(pid, now, out CameraViewSample sample))
                yaw = sample.YawDegrees;
            else if (pid <= 0 && _cameraViewService.TryGetLatest(now, out CameraViewSample latest))
                yaw = latest.YawDegrees;

            _activeMap.SetCameraView(yaw);
        }

        public void Dispose()
        {
            _coordPolling.CoordinateUpdated -= OnCoordinateUpdated;
            _coordPolling.Dispose();
            _cameraViewService.Changed -= OnCameraViewChanged;
            Stop();
        }
    }
}
