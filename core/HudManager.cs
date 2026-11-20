﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿using NG_bear.core.Logging;
using NG_bear.core.Direction;
using NG_bear.core.Hud;
using NG_bear.core.Map;
using NG_bear.core.MultiInstance;
using NG_bear.core.Overlay;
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

        // 坐标识别间隔（ms）：先降到 150ms 做对比测试（原值 10），
        // 用来观察慢速采样是否比高频更稳定；测试完再决定最终值
        private const int CoordIntervalMs = 150;

        private CancellationTokenSource? _coordCts;

        // 上一次推给地图的坐标：坐标没变就不重刷 UI，
        // 否则高速循环会把 Dispatcher 队列塞满，反而拖慢界面
        private int _lastCoordX = int.MinValue;
        private int _lastCoordY = int.MinValue;
        private int _lastCoordZ = int.MinValue;
        private string _lastCoordWorld = "";
        private int _lastCoordWorldNumber = int.MinValue;

        // XYZ 三维距离超过 50 视为传送：只记日志，轨迹断开由 MapViewModel 处理
        private const int CoordTeleportDistance = 50;

        private readonly HudViewModel _viewModel;
        private readonly MapViewModel _mapViewModel;
        private readonly IWindowManager _windowManager;
        private readonly ILogService _logService;
        private readonly OverlayLayoutStore _overlayLayoutStore;
        private readonly CoordinateRecognizer _coordRecognizer;
        private readonly DirectionHudMonitor _directionHudMonitor;
        private readonly GameInstanceManager _instanceManager;
        private readonly WaypointService _waypointService;
        private readonly WaypointPathService _waypointPathService;

        // 登录界面识别：状态机只决定它能否运行，显隐由它自己 50ms 刷新
        private readonly LoginScreenMonitor _loginScreenMonitor;

        // 日志 HUD 的聊天窗口识别：世界内输出开 / 关状态，未知帧保持最后有效状态
        private readonly ChatWindowMonitor _chatWindowMonitor;

        // 窗口跟随（句柄跟踪 / 平移 / 拖动状态）
        private readonly HudWindowFollower _follower;

        // HUD 显示策略（登录态 / 锚点 / 坐标新鲜度）
        private readonly HudVisibilityPolicy _visibility;

        // 独立标点 HUD 窗口的创建、贴靠、收放
        private readonly WaypointHudCoordinator _waypointHud;

        // 独立的 HUD 控制台窗口（F6 唤出，居中显示，跟随主 HUD 一起收放）
        private HudConsoleWindow? _console;

        // 控制台里的分块开关都是总闸：账号 HUD 跟随登录界面，
        // 日志 HUD 在世界内跟随聊天窗口、非世界内默认显示，地图由坐标新鲜度决定。
        private bool _accountHudEnabled = true;
        private bool _logHudEnabled = true;
        private bool _mapHudEnabled = true;

        // 主状态调度：只用于判断坐标 / 方向 / 光流等功能能否执行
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

        // 控制台同样是独立窗口：切走时记下它开着，返回游戏时按快照恢复（不抢焦点）
        private bool _consoleOpenAtSwitch;

        // 位置更新合并开关：拖动游戏窗口时 LOCATIONCHANGE 几乎每个像素触发一次，
        // 这里保证一个消息泵周期内最多重排一次
        private bool _updatePending;

        private DispatcherTimer? _trackWatchdog;

        // ===== 光流（相对视角旋转）=====
        // 默认关闭：平时不截图、不跑 Lucas-Kanade。
        // 只有需要方向数据的任务在开始时调用 SetOpticalFlowEnabled(true)，
        // 任务停止 / 结束时再调用 false，把采样和 CPU 一起还回去
        private bool _opticalFlowEnabled;

        // 进入布局编辑时如果光流正在采样，先临时关掉，退出编辑再恢复
        private bool _opticalFlowSuspendedForEdit;

        // ===== 地图 HUD 的坐标新鲜度 =====
        private const int MapStaleCheckMs = 250;

        private DispatcherTimer? _mapStaleTimer;

        public HudManager(
            HudViewModel viewModel,
            MapViewModel mapViewModel,
            IWindowManager windowManager,
            ILogService logService,
            OverlayLayoutStore overlayLayoutStore,
            CoordinateRecognizer coordRecognizer,
            DirectionHudMonitor directionHudMonitor,
            GameInstanceManager instanceManager,
            WaypointService waypointService,
            WaypointPathService waypointPathService,
            GameStateMachine gameStateMachine,
            LoginScreenMonitor loginScreenMonitor,
            ChatWindowMonitor chatWindowMonitor)
        {
            _viewModel = viewModel;
            _mapViewModel = mapViewModel;
            _activeMap = mapViewModel;
            _windowManager = windowManager;
            _logService = logService;
            _overlayLayoutStore = overlayLayoutStore;
            _coordRecognizer = coordRecognizer;
            _directionHudMonitor = directionHudMonitor;
            _instanceManager = instanceManager;
            _waypointService = waypointService;
            _waypointPathService = waypointPathService;
            _gameStateMachine = gameStateMachine;
            _loginScreenMonitor = loginScreenMonitor;
            _chatWindowMonitor = chatWindowMonitor;

            // 三个职责各自独立：跟随只管位置，策略只管显隐结论，标点 HUD 只管那个独立窗口
            _follower = new HudWindowFollower(windowManager, logService, GetHudWindowHandle);
            _visibility = new HudVisibilityPolicy();
            _waypointHud = new WaypointHudCoordinator(
                windowManager, waypointService, waypointPathService,
                () => _follower.TrackedHwnd);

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

        private IntPtr GetHudWindowHandle()
            => _hudWindow == null ? IntPtr.Zero : new WindowInteropHelper(_hudWindow).Handle;

        /// <summary>日志悬浮层的布局编辑态是否开启</summary>
        public bool IsLogEditMode { get; private set; }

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

            // 编辑期间冻结实时信息与后台任务：坐标 OCR、方向识别、光流采样全部暂停
            PauseLiveUpdates(enabled);

            _hudWindow.LogHud.SetEditMode(enabled);
            _hudWindow.MapHud.SetEditMode(enabled);

            // 编辑提示条：即使所有 HUD 都被关掉，也能靠它右键退出
            _hudWindow.SetEditHintVisible(enabled);

            // 控制台按钮文案跟着切换（从右键「完成调整」退出时也能同步）
            _console?.SetEditModeState(enabled);

            // 调整地图面板时先收起标点 HUD，避免挡在面板下方妨碍拖动
            if (enabled)
                _waypointHud.HideImmediate();

            // 编辑时即使前台是自己的主界面也要保持显示
            UpdateHudPositions();

            _logService.Info("HUD", enabled ? "布局编辑：开启（拖动/缩放，右键完成）" : "布局编辑：关闭");
            LogEditModeChanged?.Invoke(enabled);
        }

        /// <summary>
        /// 编辑期间冻结实时链路：坐标 OCR、方向识别、光流采样。
        /// 坐标循环本身会在 IsLogEditMode 时跳过；这里负责方向 HUD 与光流，
        /// 退出编辑后按进入前的状态恢复，不改变用户的光流开关。
        /// </summary>
        private void PauseLiveUpdates(bool paused)
        {
            _directionHudMonitor.SetManualPaused(paused);

            if (paused)
            {
                _opticalFlowSuspendedForEdit = _opticalFlowEnabled;
                if (_opticalFlowSuspendedForEdit)
                    _instanceManager.SetTrackingEnabled(false);
            }
            else
            {
                if (_opticalFlowSuspendedForEdit)
                    _instanceManager.SetTrackingEnabled(true);

                _opticalFlowSuspendedForEdit = false;
            }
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

            // 状态机只维护状态与能力，不向 HUD 或功能模块发布控制事件
            _gameStateMachine.Start();

            // 登录界面识别：HUD 自己拥有，状态机只限制它在非登录状态下不运行
            _loginScreenMonitor.WindowProvider = () => TrackedHwnd != IntPtr.Zero
                ? TrackedHwnd
                : _windowManager.FindWindow(GameProcessName);
            _loginScreenMonitor.Changed -= OnLoginScreenChanged;
            _loginScreenMonitor.Changed += OnLoginScreenChanged;
            _loginScreenMonitor.Start();

            // 日志 HUD 的聊天识别与状态机分离，只共享当前窗口和主状态门控。
            _chatWindowMonitor.WindowProvider = () => TrackedHwnd != IntPtr.Zero
                ? TrackedHwnd
                : _windowManager.FindWindow(GameProcessName);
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

            // 坐标识别：后台循环。目前只写细节日志，第二步/第三步接上地图数据与 HUD
            var coordCts = new CancellationTokenSource();
            _coordCts = coordCts;
            _ = Task.Run(() => CoordLoopAsync(coordCts));

            // 方向 HUD 识别：独立 200ms 循环；每次执行前自行查询 Direction 能力。
            // 方向分界事件同时写入视觉日志（vis_hud_anchor）：用于验证「像素位移」与
            // 真实 90° 标签变化是否成比例。只记日志，不做标定、不影响箭头。
            _directionHudMonitor.LabelTransitionDetected -= OnDirectionLabelTransition;
            _directionHudMonitor.LabelTransitionDetected += OnDirectionLabelTransition;
            _directionHudMonitor.Start();

            // 视觉相对转角：每个游戏窗口一个实例，只有前台实例在采样。
            // 主控台/HUD 只读 ActiveInstance 的数据，不共享任何光流状态。
            // 光流默认关闭：这里明确关一次，之后只有需要方向数据的任务才会打开
            _instanceManager.PropertyChanged -= OnInstanceManagerPropertyChanged;
            _instanceManager.PropertyChanged += OnInstanceManagerPropertyChanged;
            _instanceManager.SetTrackingEnabled(false);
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
            MapViewModel target = active?.MapData ?? _mapViewModel;
            if (ReferenceEquals(target, _activeMap)) return;

            _activeMap = target;
            if (target.WaypointSource == null) target.WaypointSource = _waypointService;
            _hudWindow?.MapHud.AttachViewModel(target);

            // 标点 HUD 跟着换数据源；换源后收起，等用户重新按 Alt+V
            if (_hudWindow != null)
                _waypointHud.Attach(target, _hudWindow.MapHud);

            // 换窗口后坐标去重状态作废：第一帧必须能推到地图上
            ResetCoordinateDedupe();
            SyncMapVisibility();

            _logService.Detail("多开", active == null
                ? "前台实例为空，HUD 使用占位地图数据"
                : $"HUD 地图数据切换为 0x{active.Hwnd.ToInt64():X}");
        }

        /// <summary>
        /// 方向 HUD 的分界事件（在 HUD 循环线程上触发）：转给「前台实例」的光流模块记录锚点。
        /// 标签观测本身只属于前台窗口，后台窗口不参与标定。
        /// </summary>
        private void OnDirectionLabelTransition(HudTransitionEvent transition)
            => _instanceManager.ActiveInstance?.FlowTracker.NoteHudTransition(transition);

        /// <summary>光流当前是否处于开启状态（供任务查询）</summary>
        public bool IsOpticalFlowEnabled => _opticalFlowEnabled;

        /// <summary>
        /// 光流总开关。默认关闭，由需要方向数据的任务成对调用：
        /// 任务开始 set true，任务停止 / 结束 set false。
        /// 开启前查询能力；运行期间状态变为不允许时，由光流循环自行暂停采样。
        /// </summary>
        public bool SetOpticalFlowEnabled(bool enabled)
        {
            if (enabled && !_gameStateMachine.CanExecute(GameCapability.OpticalFlow))
            {
                _logService.Detail("光流", "当前状态禁止光流，忽略开启请求");
                return false;
            }

            _opticalFlowEnabled = enabled;
            _instanceManager.SetTrackingEnabled(enabled);
            _logService.Info("光流", enabled ? "开启（任务需要方向数据）" : "关闭（任务已停止）");
            return true;
        }

        public void Stop()
        {
            _gameStateMachine.Stop();

            // 先退订再停：停的过程会触发一次结论复位，不通知已经销毁的 HUD
            _loginScreenMonitor.Changed -= OnLoginScreenChanged;
            _loginScreenMonitor.Stop();
            _chatWindowMonitor.Changed -= OnChatWindowChanged;
            _chatWindowMonitor.Stop();

            // 光流状态复位，不能让上次的任务残留
            _opticalFlowEnabled = false;
            _opticalFlowSuspendedForEdit = false;

            StopWatchdog();
            _mapStaleTimer?.Stop();
            _mapStaleTimer = null;

            // 方向 HUD 循环先停：它与坐标识别共用同一个 OCR 引擎
            _directionHudMonitor.LabelTransitionDetected -= OnDirectionLabelTransition;
            _directionHudMonitor.Stop();

            // 视觉循环也停：它每 100ms 截一次整帧，不停会持续占用 CPU
            _instanceManager.PropertyChanged -= OnInstanceManagerPropertyChanged;
            _instanceManager.Stop();

            _waypointService.Changed -= OnWaypointDataChanged;

            // 坐标循环再停：OCR 较重，停辅助后不应再占用资源
            _coordCts?.Cancel();
            _coordCts = null;

            // 先摘钩子再关窗口：否则最后一次位置回调可能落在已经关闭的窗口上
            _follower.Stop();

            CloseHud();

            // 坐标去重状态也复位：重新启动后第一帧坐标要能推给地图
            _lastCoordX = int.MinValue;
            _lastCoordY = int.MinValue;
            _lastCoordZ = int.MinValue;
            _lastCoordWorld = "";
            _lastCoordWorldNumber = int.MinValue;

            // 布局编辑态跟着窗口一起收掉，主界面按钮同步复位
            IsLogEditMode = false;
            LogEditModeChanged?.Invoke(false);
            _logService.Info("HUD", "已停止");
        }

        // ===== 账号 HUD（本轮由控制台手动开关，显隐由窗口活跃度收口）=====

        private void ShowHud()
        {
            // 游戏窗口没了就不用显示（多开时以被跟踪的那个实例为准）
            IntPtr gameHwnd = TrackedHwnd != IntPtr.Zero
                ? TrackedHwnd
                : _windowManager.FindWindow(GameProcessName);
            if (gameHwnd == IntPtr.Zero) return;

            if (_hudWindow == null)
                CreateHudWindow();
            if (_hudWindow == null) return;

            // 定位和显隐统一交给 UpdateHudPositions：
            // 它会先判断窗口活不活跃（窗口切换优先级最高），活跃时才按登录态显示。
            // 这样「切回游戏」不用再等状态机重新识别，前台事件一到就能立刻出现
            UpdateHudPositions();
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
                _overlayLayoutStore, _waypointService);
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

            // 独立的 HUD 控制台：和主 HUD 同一生命周期，初始隐藏
            CreateConsole();

            // 位置 / 尺寸立刻对齐客户区
            _follower.Follow();
            _waypointHud.UpdatePlacement();
            UpdateConsolePlacement();

            // 两个 HUD 初始都是隐藏的，由 UpdateHudPositions 决定何时出现
            _hudWindow.AccountHud.Transition.ResetToHidden();
            _hudWindow.LogHud.Transition.ResetToHidden();
        }

        /// <summary>
        /// 创建 HUD 控制台：独立顶层窗口，居中在游戏客户区，F6 呼出。
        /// 和标点 HUD 一样先 Show 一次拿句柄、设样式并登记前台豁免，
        /// 这样它被激活时状态机不会把主 HUD 当成「游戏切走了」。
        /// </summary>
        private void CreateConsole()
        {
            if (_console != null) return;

            var console = new HudConsoleWindow(_windowManager, () => TrackedHwnd)
            {
                ShowActivated = false
            };

            // F6 只在游戏前台（或前台是本程序 HUD）时响应，主界面输入时不会误触
            console.CanHandleHotkey = () =>
            {
                IntPtr hwnd = TrackedHwnd;
                return hwnd != IntPtr.Zero
                    && (_windowManager.IsForeground(hwnd) || _windowManager.IsForegroundExempt());
            };

            console.StateProvider = () =>
                (_accountHudEnabled, _logHudEnabled, _mapHudEnabled, IsLogEditMode,
                 CurrentRadarSize());

            console.SectionEnabledChanged += OnConsoleSectionEnabledChanged;
            console.RadarSizeRequested += OnConsoleRadarSizeRequested;

            // 进入布局编辑时先收起控制台：它是铺满客户区的遮罩，
            // 不收起就挡住要拖动的日志 / 地图面板；编辑结束再按 F6 唤出
            console.LayoutEditRequested += () =>
            {
                if (!IsLogEditMode)
                {
                    _console?.HideImmediate();

                    // 收起遮罩后把前台交还游戏，用户可以直接拖动 HUD 面板
                    IntPtr gameHwnd = TrackedHwnd;
                    if (gameHwnd != IntPtr.Zero)
                        _windowManager.Activate(gameHwnd);
                }

                SetLogEditMode(!IsLogEditMode);
            };

            console.InitializeHidden();

            IntPtr consoleHwnd = new WindowInteropHelper(console).Handle;
            if (consoleHwnd != IntPtr.Zero)
            {
                _windowManager.SetHudStyles(consoleHwnd);
                _windowManager.RegisterForegroundExempt(consoleHwnd);
            }

            _console = console;
            console.SyncState(_accountHudEnabled, _logHudEnabled, _mapHudEnabled, IsLogEditMode,
                CurrentRadarSize());
            UpdateConsolePlacement();
        }

        /// <summary>控制台开关：只改对应 HUD 的显示判定，然后立刻重算一次显隐</summary>
        private void OnConsoleSectionEnabledChanged(HudConsoleSection section, bool enabled)
        {
            switch (section)
            {
                case HudConsoleSection.Account:
                    _accountHudEnabled = enabled;
                    break;
                case HudConsoleSection.Log:
                    _logHudEnabled = enabled;
                    break;
                case HudConsoleSection.Map:
                    _mapHudEnabled = enabled;
                    break;
                default:
                    return;
            }

            UpdateHudPositions();
            _logService.Info("控制台", $"{GetSectionName(section)}：{(enabled ? "显示" : "隐藏")}");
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

        /// <summary>控制台只在打开时跟随游戏窗口重新居中；隐藏时不用每像素重排</summary>
        private void UpdateConsolePlacement()
        {
            if (_console == null || !_console.IsOpen) return;
            _console.UpdatePlacement();
        }

        private void HideHud(string reason)
        {
            if (_hudWindow == null) return;

            var transition = _hudWindow.AccountHud.Transition;
            if (!transition.IsVisible || transition.IsHiding) return;

            // 如果编辑弹窗还开着，强制关掉（放弃未保存的修改）
            _viewModel.ForceCloseDialog();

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
            if (_console != null)
            {
                var consoleHwnd = new WindowInteropHelper(_console).Handle;
                if (consoleHwnd != IntPtr.Zero)
                    _windowManager.UnregisterForegroundExempt(consoleHwnd);

                _console.Close();
                _console = null;
            }

            // 标点 HUD 引用着地图控件，必须先关，否则 MapHud 销毁后它还在监听
            _waypointHud.Close();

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
            _consoleOpenAtSwitch = false;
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

            var gameHwnd = _instanceManager.ActiveInstance?.Hwnd
                           ?? _windowManager.FindWindow(GameProcessName);

            // 句柄变了（游戏刚启动 / 游戏重启）就重新挂钩子，否则收不到任何位置事件
            if (gameHwnd != TrackedHwnd)
                _follower.Track(gameHwnd);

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
            UpdateConsolePlacement();

            // ===== 组件层：窗口已可见，各 HUD 只管自己的业务 =====
            // 账号 HUD：控制台总开关 + 识别到登录界面，两条都满足才出现。
            // 识别器 50ms 自己刷新，状态机只决定它是否运行
            bool accountHudActive = _accountHudEnabled
                && gameForeground
                && _loginScreenMonitor.IsVisible
                && _loginScreenMonitor.AnchorRect != System.Drawing.Rectangle.Empty;
            bool logVisible = _visibility.ShouldShowLog(
                _logHudEnabled,
                _gameStateMachine.CurrentState,
                _chatWindowMonitor.CurrentState,
                IsLogEditMode);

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
                HideHud(_accountHudEnabled ? "登录界面不可见" : "控制台关闭账号 HUD");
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
                _consoleOpenAtSwitch = _console?.IsOpen == true;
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

            // 控制台同样跟随主 HUD 一起收起（下次按 F6 再唤出）
            _console?.HideImmediate();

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
                _consoleOpenAtSwitch = false;
                return;
            }

            bool waypointWasOpen = _waypointOpenAtSwitch;
            bool consoleWasOpen = _consoleOpenAtSwitch;
            _hiddenByWindowSwitch = false;
            _waypointOpenAtSwitch = false;
            _consoleOpenAtSwitch = false;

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

            // 切走前开着的控制台恢复显示，但不抢焦点
            if (consoleWasOpen)
                _console?.RestoreOpen();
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

            IntPtr activeHwnd = _instanceManager.ActiveInstance?.Hwnd ?? IntPtr.Zero;
            IntPtr trackedHwnd = TrackedHwnd != IntPtr.Zero
                ? TrackedHwnd
                : _windowManager.FindWindow(GameProcessName);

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
            UpdateConsolePlacement();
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
        }

        /// <summary>跟踪句柄变化时拖拽状态作废：HUD 不能一直停在透明状态</summary>
        private void OnGameWindowDragCancelled()
        {
            if (_hudWindow != null)
                _hudWindow.Opacity = 1;
        }

        /// <summary>
        /// 收到窗口事件后的完整判定请求：只置一个标志位再排队，
        /// 拖动窗口时一帧内触发几十次也只会真正重排一次。
        /// 回调本身在 UI 线程（OUTOFCONTEXT 跟着安装线程走），这里只做合并。
        ///
        /// 优先级用 Send（最高）：以前用 Render，拖动时如果状态机在刷日志（Normal）、
        /// 绑定（DataBind）有活，重排就会被一直往后推，表现就是「悬浮窗跟不上游戏窗口」。
        /// 位置跟随已经在 HudWindowFollower 的位置事件回调里同步做完了，
        /// 这里只处理显隐这类重活，用最高优先级也不会拖慢 UI。
        /// </summary>
        private void ScheduleUpdate()
        {
            if (_updatePending) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            _updatePending = true;
            dispatcher.InvokeAsync(
                new Action(() =>
                {
                    _updatePending = false;
                    UpdateHudPositions();
                }),
                DispatcherPriority.Send);
        }

        /// <summary>
        /// 地图 HUD 的显隐只看「有没有坐标」这一条业务规则：
        /// 有坐标就显示，没有（登录界面 / 还没进世界）就收起。
        /// 布局编辑时强制显示，否则没坐标时没法调地图面板的位置和大小。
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

            // 布局编辑时不论控制台开关都显示地图面板，编辑结束再按开关状态收起
            var target = (_mapHudEnabled || IsLogEditMode)
                         && _visibility.ShouldShowMap(_activeMap.HasData, gameForeground, IsLogEditMode)
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (_hudWindow.MapHud.Visibility != target)
                _hudWindow.MapHud.Visibility = target;
        }

        /// <summary>切窗口后清空坐标去重状态：新窗口的第一帧必须能推到地图上</summary>
        private void ResetCoordinateDedupe()
        {
            _lastCoordX = int.MinValue;
            _lastCoordY = int.MinValue;
            _lastCoordZ = int.MinValue;
            _lastCoordWorld = "";
            _lastCoordWorldNumber = int.MinValue;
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

            var gameHwnd = TrackedHwnd != IntPtr.Zero
                ? TrackedHwnd
                : _windowManager.FindWindow(GameProcessName);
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
            var gameHwnd = TrackedHwnd != IntPtr.Zero
                ? TrackedHwnd
                : _windowManager.FindWindow(GameProcessName);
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

                SyncMapVisibility();
                _waypointHud.SyncVisibility(_hudWindow.MapHud.Visibility == Visibility.Visible);
            };
            _mapStaleTimer.Start();
        }

        /// <summary>
        /// 坐标识别循环：只做识别和细节日志，不碰任何 UI。
        /// 每轮重新判断窗口 / 前台；识别失败直接跳过，单轮异常也只记一条，绝不让循环退出。
        /// </summary>
        private async Task CoordLoopAsync(CancellationTokenSource cts)
        {
            var token = cts.Token;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        // 每次执行前查询能力：登录 / Unknown 状态不截图、不 OCR。
                        // 布局编辑时同样暂停：识别结果不推 UI，轨迹 / 任务全部冻结
                        if (!_gameStateMachine.CanExecute(GameCapability.Coordinates) || IsLogEditMode)
                        {
                            try { await Task.Delay(CoordIntervalMs, token); }
                            catch (TaskCanceledException) { break; }
                            continue;
                        }

                        // 只识别前台实例：后台窗口不截图、不 OCR，坐标数据也不会串到别的窗口
                        GameInstance? instance = _instanceManager.ActiveInstance;
                        var coord = instance == null
                            ? new CoordinateResult()
                            : _coordRecognizer.Recognize(instance.Hwnd);

                        if (instance != null && coord.IsFound)
                        {
                            // 记录识别成功的时间：地图显隐按它判断坐标是否新鲜
                            _visibility.MarkCoordinateFound();

                            _logService.Detail("坐标",
                                $"hwnd=0x{instance.Hwnd.ToInt64():X} X:{coord.X} Y:{coord.Y} Z:{coord.Z} | {coord.WorldName}-{coord.WorldNumber}");

                            // 传送判定：XYZ 三维距离超过 50 只记日志；
                            // 轨迹断开、清空旧轨迹由 MapViewModel 自己处理。
                            // 世界编号 OCR 会抖（3 偶尔读成 0），这里只比世界名
                            bool sameWorld = !string.IsNullOrEmpty(coord.WorldName)
                                && string.Equals(coord.WorldName, _lastCoordWorld, StringComparison.Ordinal);

                            if (sameWorld && _lastCoordX != int.MinValue)
                            {
                                long dx = (long)coord.X - _lastCoordX;
                                long dy = (long)coord.Y - _lastCoordY;
                                long dz = (long)coord.Z - _lastCoordZ;

                                if (dx * dx + dy * dy + dz * dz >
                                    (long)CoordTeleportDistance * CoordTeleportDistance)
                                {
                                    _logService.Detail("坐标",
                                        $"传送: ({_lastCoordX},{_lastCoordY},{_lastCoordZ}) -> " +
                                        $"({coord.X},{coord.Y},{coord.Z})，轨迹断开");
                                }
                            }

                            // 坐标没变就不推 UI：高速循环下每帧重建轨迹会把 Dispatcher 塞满，
                            // 反而让界面掉帧；朝向 / 轨迹本来也只在移动时才需要更新
                            bool changed = coord.X != _lastCoordX
                                || coord.Y != _lastCoordY
                                || coord.Z != _lastCoordZ
                                || coord.WorldNumber != _lastCoordWorldNumber
                                || !string.Equals(coord.WorldName, _lastCoordWorld, StringComparison.Ordinal);

                            if (changed)
                            {
                                _lastCoordX = coord.X;
                                _lastCoordY = coord.Y;
                                _lastCoordZ = coord.Z;
                                _lastCoordWorld = coord.WorldName;
                                _lastCoordWorldNumber = coord.WorldNumber;

                                MapViewModel targetMap = instance.MapData;

                                // 更新地图数据必须在 UI 线程：ViewModel 里要改 ObservableCollection。
                                // 用 BeginInvoke 而不是 Invoke：识别线程不阻塞等待 UI
                                var dispatcher = Application.Current?.Dispatcher;
                                if (dispatcher != null)
                                {
                                    _ = dispatcher.BeginInvoke(new Action(() =>
                                    {
                                        targetMap.UpdateCoordinate(
                                            coord.X, coord.Y, coord.Z, coord.WorldName, coord.WorldNumber);

                                        // 第一帧坐标到手时地图还是隐藏的，这里直接补一次显示
                                        SyncMapVisibility();
                                    }));
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // 截图 / OCR 异常不能把循环带死，下一轮继续
                        _logService.Detail("坐标", $"识别异常: {ex.Message}");
                    }

                    try
                    {
                        await Task.Delay(CoordIntervalMs, token);
                    }
                    catch (TaskCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                // 只在循环彻底退出后释放：Stop 里只 Cancel，不 Dispose，
                // 否则 Task.Delay 正拿着 token 时会抛 ObjectDisposedException
                cts.Dispose();
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
