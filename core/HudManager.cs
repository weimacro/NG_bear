using NG_bear.core.Logging;
using NG_bear.core.Direction;
using NG_bear.core.Map;
using NG_bear.core.MultiInstance;
using NG_bear.core.Overlay;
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

        private readonly ILoginStateMachine _stateMachine;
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

        // 当前 HUD 正在展示的地图数据：跟着前台实例切换（无实例时用 DI 里的占位 ViewModel）
        private MapViewModel _activeMap;

        // 唯一的全屏透明 HUD 窗口：账号 HUD 和日志悬浮层都是它根 Canvas 上的 UserControl
        private UnifiedHudWindow? _hudWindow;

        // 独立的标点 HUD 窗口：锁定在地图面板下方，按 V 唤出（可点击）
        private WaypointHudWindow? _waypointHudWindow;

        // 当前已被 WinEventHook 跟踪的游戏窗口；句柄变了（游戏重启）要重挂
        private IntPtr _trackedHwnd = IntPtr.Zero;

        // 统一窗口当前的尺寸（物理像素）：= 上次同步过的游戏客户区尺寸。
        // 拖动窗口时尺寸不变，只需要平移；缩放时才补一次 Resize，少发 WM_SIZE
        private System.Drawing.Size _hudWindowSize;

        // 统一窗口的鼠标穿透状态（WS_EX_TRANSPARENT）。
        // 账号 HUD 隐藏、日志也不在编辑态时整窗穿透：这样日志面板那块半透明区域
        // 不会挡住游戏点击（alpha>0 的像素在系统层一定会命中窗口）。
        // 账号 HUD 可见 / 日志编辑中时才关掉穿透，让按钮和面板能收到鼠标
        private bool _clickThrough;
        private bool _clickThroughApplied;

        // 状态机最近一次广播的登录态：只代表「登录界面在不在」，
        // 真正显不显示还要叠加窗口活跃度（前台切换优先级更高）
        private bool _isLogin;

        // 状态机最近一次给出的用户名输入框屏幕矩形（账号 HUD 的锚点来源）
        private System.Drawing.Rectangle _loginInputRect = System.Drawing.Rectangle.Empty;

        // 锚点相对游戏客户区左上角的偏移：窗口内部布局只认这个相对坐标，
        // 拖动游戏窗口时相对坐标不变，内部一个控件都不用重排
        private System.Drawing.Point _loginInputOffset;
        private bool _hasInputOffset;

        // 状态机说「登录界面消失」时再等一小段才收账号 HUD：
        // 识别偶尔会抖一帧 false，随后马上又 true，立刻隐藏就会闪一下；
        // 真正点登录的情况走 LoginButtonClicked，仍然是立即隐藏
        private const int LoginGoneGraceMs = 600;
        private DispatcherTimer? _loginGoneTimer;

        // 位置更新合并开关：拖动游戏窗口时 LOCATIONCHANGE 几乎每个像素触发一次，
        // 这里保证一个消息泵周期内最多重排一次
        private bool _updatePending;

        // 游戏窗口正在被拖动 / 缩放（EVENT_SYSTEM_MOVESIZESTART ~ END 之间）。
        // 这段时间整块 HUD 透明、也不做任何位置同步，松手才瞬间挪到位再显示
        private bool _gameWindowDragging;

        private DispatcherTimer? _trackWatchdog;

        // ===== 地图 HUD 的坐标新鲜度 =====
        // 识别不到坐标超过 1 秒就把地图 HUD 收起来（连同下方标点窗口），
        // 恢复识别后由同一个定时器重新显示；避免地图一直挂着上一帧的陈旧画面
        private const int MapStaleMs = 1000;
        private const int MapStaleCheckMs = 250;

        // 最近一次成功识别到坐标的时间戳（Environment.TickCount64，识别线程写、UI 线程读）
        private long _lastCoordFoundAt;
        private DispatcherTimer? _mapStaleTimer;

        public HudManager(
            ILoginStateMachine stateMachine,
            HudViewModel viewModel,
            MapViewModel mapViewModel,
            IWindowManager windowManager,
            ILogService logService,
            OverlayLayoutStore overlayLayoutStore,
            CoordinateRecognizer coordRecognizer,
            DirectionHudMonitor directionHudMonitor,
            GameInstanceManager instanceManager,
            WaypointService waypointService,
            WaypointPathService waypointPathService)
        {
            _stateMachine = stateMachine;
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

            // 占位地图数据也接上标点服务，HUD 一启动就能画标点
            _mapViewModel.WaypointSource = waypointService;
        }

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
            _hudWindow.LogHud.SetEditMode(enabled);
            _hudWindow.MapHud.SetEditMode(enabled);

            // 调整地图面板时先收起标点 HUD，避免挡在面板下方妨碍拖动
            if (enabled)
                _waypointHudWindow?.HideImmediate();

            // 编辑时即使前台是自己的主界面也要保持显示
            UpdateHudPositions();

            _logService.Info("HUD", enabled ? "布局编辑：开启（拖动/缩放，右键完成）" : "布局编辑：关闭");
            LogEditModeChanged?.Invoke(enabled);
        }

        public void Start()
        {
            // 订阅状态机事件
            _stateMachine.LoginStateChanged += OnLoginStateChanged;
            _stateMachine.LoginButtonClicked += OnLoginButtonClicked;
            _stateMachine.LoginInputBoundsChanged += OnLoginInputBoundsChanged;
            // 启动状态机循环
            _stateMachine.Start();

            // 拖拽 / 缩放游戏窗口时让 HUD 隐身，松手再瞬间出现
            _windowManager.GameWindowMoveStarted += OnGameWindowMoveStarted;
            _windowManager.GameWindowMoveEnded += OnGameWindowMoveEnded;

            // 统一 HUD 窗口常驻：账号 HUD 和日志悬浮层都挂在它的根 Canvas 上，
            // 各自的显隐由 UpdateHudPositions 控制。
            // Start 由主界面按钮在 UI 线程调用，WinEventHook 必须装在 UI 线程才收得到回调
            _lastCoordFoundAt = Environment.TickCount64;
            CreateHudWindow();
            UpdateHudPositions();
            StartWatchdog();
            StartMapStaleTimer();

            // 坐标识别：后台循环。目前只写细节日志，第二步/第三步接上地图数据与 HUD
            var coordCts = new CancellationTokenSource();
            _coordCts = coordCts;
            _ = Task.Run(() => CoordLoopAsync(coordCts));

            // 方向 HUD 识别：独立 200ms 循环，只做标签观测与结构化日志。
            // 本轮不修改地图箭头，也不计算绝对方向。
            _directionHudMonitor.Start();

            // 方向分界事件同时写入视觉日志（vis_hud_anchor）：用于验证「像素位移」与
            // 真实 90° 标签变化是否成比例。只记日志，不做标定、不影响箭头。
            _directionHudMonitor.LabelTransitionDetected -= OnDirectionLabelTransition;
            _directionHudMonitor.LabelTransitionDetected += OnDirectionLabelTransition;

            // 视觉相对转角：每个游戏窗口一个实例，只有前台实例在采样。
            // 主控台/HUD 只读 ActiveInstance 的数据，不共享任何光流状态。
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
            MapViewModel target = active?.MapData ?? _mapViewModel;
            if (ReferenceEquals(target, _activeMap)) return;

            _activeMap = target;
            if (target.WaypointSource == null) target.WaypointSource = _waypointService;
            _hudWindow?.MapHud.AttachViewModel(target);

            // 标点 HUD 跟着换数据源；换源后收起，等用户重新按 V
            if (_hudWindow != null)
                _waypointHudWindow?.Attach(target, _hudWindow.MapHud);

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

        public void Stop()
        {
            // 先退订再停状态机：避免正在跑的那一轮循环在停止瞬间又广播一次事件
            _stateMachine.LoginStateChanged -= OnLoginStateChanged;
            _stateMachine.LoginButtonClicked -= OnLoginButtonClicked;
            _stateMachine.LoginInputBoundsChanged -= OnLoginInputBoundsChanged;
            _stateMachine.Stop();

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
            _windowManager.StopWindowTracking();
            _trackedHwnd = IntPtr.Zero;

            _windowManager.GameWindowMoveStarted -= OnGameWindowMoveStarted;
            _windowManager.GameWindowMoveEnded -= OnGameWindowMoveEnded;
            _gameWindowDragging = false;

            CloseHud();
            CancelLoginGoneHide();

            // 停止后旧锚点和登录态都作废：重新启动时等状态机重新识别、重新给位置
            _loginInputRect = System.Drawing.Rectangle.Empty;
            _hasInputOffset = false;
            _isLogin = false;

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

        private void OnLoginStateChanged(bool isLogin)
        {
            // 状态机在后台线程触发事件，更新 UI 必须切回 UI 线程
            Application.Current.Dispatcher.Invoke(() =>
            {
                // 先记住登录态：UpdateHudPositions 靠它决定账号 HUD 该不该显示
                _isLogin = isLogin;

                if (isLogin)
                {
                    CancelLoginGoneHide();
                    ShowHud();
                }
                else
                {
                    // 离开登录界面：锚点也一并作废，下次登录界面出现时等状态机重新给出位置。
                    // 隐藏先等一小段：识别偶尔抖一帧 false，随后马上又 true，立刻隐藏就会闪一下
                    _loginInputRect = System.Drawing.Rectangle.Empty;
                    _hasInputOffset = false;
                    ScheduleLoginGoneHide();
                }

                // 状态每轮转一次就对一遍句柄和位置：游戏重启后旧句柄收不到任何事件
                UpdateHudPositions();
            });
        }

        /// <summary>
        /// 状态机检测到用户点了登录按钮（后台线程触发）：用户已经确认要切界面，
        /// 不用再等状态机 250ms 隐藏确认，立刻收账号 HUD
        /// </summary>
        private void OnLoginButtonClicked()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            dispatcher.BeginInvoke(new Action(() =>
            {
                CancelLoginGoneHide();
                HideHud("点击登录按钮");
            }), DispatcherPriority.Normal);
        }

        /// <summary>
        /// 登录界面消失时的延迟隐藏：600ms 内如果状态又变回 true（识别抖动），取消隐藏，
        /// 避免 HUD 收掉又显示闪一下；持续 false 才真的收掉
        /// </summary>
        private void ScheduleLoginGoneHide()
        {
            if (_hudWindow == null) return;

            var transition = _hudWindow.AccountHud.Transition;
            if (!transition.IsVisible || transition.IsHiding) return;

            if (_loginGoneTimer == null)
            {
                _loginGoneTimer = new DispatcherTimer(DispatcherPriority.Normal)
                {
                    Interval = TimeSpan.FromMilliseconds(LoginGoneGraceMs)
                };
                _loginGoneTimer.Tick += (s, e) =>
                {
                    _loginGoneTimer!.Stop();
                    if (!_isLogin) HideHud("登录界面消失");
                };
            }

            _loginGoneTimer.Stop();
            _loginGoneTimer.Start();
        }

        private void CancelLoginGoneHide() => _loginGoneTimer?.Stop();

        /// <summary>
        /// 状态机回传用户名输入框的屏幕矩形（后台线程触发）。
        /// 这里换算成「相对客户区」的偏移交给账号 HUD：内部布局只认相对坐标，
        /// 拖动游戏窗口时相对坐标不变，跟随只需要平移整个窗口。
        /// </summary>
        private void OnLoginInputBoundsChanged(System.Drawing.Rectangle bounds)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            dispatcher.BeginInvoke(new Action(() =>
            {
                _loginInputRect = bounds;

                // 记下锚点相对客户区的偏移：之后拖动游戏窗口只用这个偏移，
                // 不用等状态机重新模板匹配（它只在登录界面出现 / 变化时才给新坐标）
                var gameHwnd = _windowManager.FindWindow(GameProcessName);
                var client = gameHwnd != IntPtr.Zero
                    ? _windowManager.GetClientScreenRect(gameHwnd)
                    : System.Drawing.Rectangle.Empty;

                if (client.Width > 0 && client.Height > 0)
                {
                    _loginInputOffset = new System.Drawing.Point(
                        bounds.X - client.X, bounds.Y - client.Y);
                    _hasInputOffset = true;

                    // 窗口铺满客户区，内部布局只需要「输入框相对客户区」的坐标
                    _hudWindow?.AccountHud.SetAnchor(new System.Drawing.Rectangle(
                        _loginInputOffset.X, _loginInputOffset.Y,
                        bounds.Width, bounds.Height));
                }
                else
                {
                    _hasInputOffset = false;
                }

                // 顺手把窗口撑到客户区并摆到位，保证第一次显示之前内部按钮就已经落对位置
                FollowGameWindow();

                // 锚点是「显示 HUD」的必要条件：如果登录态已经打开但之前还没有锚点，
                // 这里补一次显隐判定，不用等下一次看门狗轮询
                if (_isLogin) ScheduleUpdate();
            }), DispatcherPriority.Render);
        }

        // ===== 账号 HUD（状态机决定「登录界面在不在」，显隐由窗口活跃度收口）=====

        private void ShowHud()
        {
            // 游戏窗口没了就不用显示（多开时以被跟踪的那个实例为准）
            IntPtr gameHwnd = _trackedHwnd != IntPtr.Zero
                ? _trackedHwnd
                : _windowManager.FindWindow(GameProcessName);
            if (gameHwnd == IntPtr.Zero) return;

            if (_hudWindow == null)
                CreateHudWindow();
            if (_hudWindow == null) return;

            // 定位和显隐统一交给 UpdateHudPositions：
            // 它会先判断窗口活不活跃（窗口切换优先级最高），活跃时才按 _isLogin 显示。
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

            // 新窗口尺寸未知，先清掉缓存，让下一次 FollowGameWindow 一定补一次 Resize
            _hudWindowSize = System.Drawing.Size.Empty;

            // WPF 窗口要先有 HWND 才能设置原生窗口样式
            _hudWindow.Show();

            var hwnd = new WindowInteropHelper(_hudWindow).Handle;
            _windowManager.SetHudStyles(hwnd);        // 从 Alt+Tab 列表里去掉
            _windowManager.SetNoActivate(hwnd, true); // 列表模式：点了也不抢游戏焦点
            // 初始两个 HUD 都隐藏：整窗穿透，鼠标全部落到游戏上
            _windowManager.SetClickThrough(hwnd, true);
            _clickThrough = true;
            _clickThroughApplied = true;
            _windowManager.RegisterForegroundExempt(hwnd);

            // 独立的标点 HUD 窗口：和统一 HUD 一起创建，初始隐藏
            CreateWaypointHudWindow();

            // 位置 / 尺寸立刻对齐客户区
            FollowGameWindow();
            _waypointHudWindow?.UpdatePlacement();

            // 两个 HUD 初始都是隐藏的，由 UpdateHudPositions 决定何时出现
            _hudWindow.AccountHud.Transition.ResetToHidden();
            _hudWindow.LogHud.Transition.ResetToHidden();
        }

        /// <summary>
        /// 创建独立的标点 HUD 窗口：它是真正的顶层窗口，不挂在统一 HUD 的 Canvas 上，
        /// 所以列表 / 按钮不受整窗鼠标穿透影响，可以直接点击。
        /// </summary>
        private void CreateWaypointHudWindow()
        {
            if (_waypointHudWindow != null || _hudWindow == null) return;

            _waypointHudWindow = new WaypointHudWindow(
                _windowManager, _waypointService, _waypointPathService)
            {
                ShowActivated = false,
                // V 只在游戏前台（或前台是本程序 HUD）时响应，避免在主界面输入时误触发
                CanHandleHotkey = () => _trackedHwnd != IntPtr.Zero
                    && (_windowManager.IsForeground(_trackedHwnd)
                        || _windowManager.IsForegroundExempt())
            };

            _waypointHudWindow.Attach(_activeMap, _hudWindow.MapHud);
            _waypointHudWindow.InitializeHidden();

            var hwnd = new WindowInteropHelper(_waypointHudWindow).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetHudStyles(hwnd);
                _windowManager.RegisterForegroundExempt(hwnd);
            }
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

            // 账号 HUD 已经收起：只剩日志展示（不需要鼠标），整窗恢复穿透。
            // 标点 HUD 是独立窗口，不受这里的穿透状态影响
            SetWindowClickThrough(!IsLogEditMode);

            // 带上原因：反复点击时如果还闪，日志能直接看出是哪条路径收掉的
            _logService.Info("HUD", $"隐藏（{reason}）");
        }

        private void CloseHud()
        {
            // 标点 HUD 引用着地图控件，必须先关，否则 MapHud 销毁后它还在监听
            if (_waypointHudWindow != null)
            {
                var waypointHwnd = new WindowInteropHelper(_waypointHudWindow).Handle;
                if (waypointHwnd != IntPtr.Zero)
                    _windowManager.UnregisterForegroundExempt(waypointHwnd);

                _waypointHudWindow.Close();
                _waypointHudWindow = null;
            }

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
            _hudWindowSize = System.Drawing.Size.Empty;
            _clickThroughApplied = false;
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
            if (gameHwnd != _trackedHwnd)
                TrackWindow(gameHwnd);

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

                // 游戏不在前台时，独立标点 HUD 也一起收起
                _waypointHudWindow?.HideImmediate();

                // 拖动 / 缩放期间本来就是透明的，不要在这里把它拉回来
                if (!_gameWindowDragging)
                    _hudWindow.Opacity = 0;
                return;
            }

            if (!_gameWindowDragging)
                _hudWindow.Opacity = 1;

            var client = _windowManager.GetClientScreenRect(gameHwnd);
            if (client.Width <= 0 || client.Height <= 0)
            {
                SetWindowClickThrough(true);
                _hudWindow.Opacity = 0;
                return;
            }

            // 位置部分和拖拽跟随共用同一份代码，保证两条路径不会打架
            FollowGameWindow(client);

            // ===== 组件层：窗口已可见，各 HUD 只管自己的业务 =====
            // 账号 HUD：以用户名输入框为唯一锚点，还没拿到锚点时先不显示
            bool hasAnchor = _loginInputRect.Width > 0 && _loginInputRect.Height > 0;
            bool accountHudActive = _isLogin && hasAnchor && gameForeground;

            // 鼠标穿透：账号 HUD 可见 / 日志编辑中时关掉穿透，其余时候整窗穿透。
            // 日志面板是半透明的（alpha>0），不穿透的话系统会认为点在窗口上，游戏就点不动了。
            // 标点 HUD 是独立窗口，和这里的穿透状态无关
            SetWindowClickThrough(!(accountHudActive || IsLogEditMode));

            // 日志悬浮层：常驻显示
            var logTransition = _hudWindow.LogHud.Transition;
            if (!logTransition.IsVisible || logTransition.IsHiding)
                logTransition.Show(GetLogOverlayEdge());

            // 地图 HUD：只判断有没有坐标
            SyncMapVisibility();

            // 标点 HUD 贴在地图面板下方；地图没显示时它也一起收起
            // （录制 / 追踪运行中不打断，由 HideIfIdle 判断）
            if (_hudWindow.MapHud.Visibility == Visibility.Visible)
                _waypointHudWindow?.UpdatePlacement();
            else
                _waypointHudWindow?.HideIfIdle();

            var accountTransition = _hudWindow.AccountHud.Transition;
            if (accountHudActive && (!accountTransition.IsVisible || accountTransition.IsHiding))
            {
                accountTransition.Show(GetAccountHudEdge());
                _logService.Info("HUD", "显示");
            }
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
        /// 位置跟随：读客户区 → 平移 / 撑满统一窗口 → 把输入框相对坐标交给账号 HUD。
        /// 全程纯 Win32，不碰任何 WPF 属性、不做 FindWindow 枚举，开销只有几次系统调用。
        ///
        /// 这是 WinEventHook 的位置事件回调（OUTOFCONTEXT，投递到安装线程的消息队列，
        /// 所以本来就在 UI 线程上），必须在这一步同步做完、不排 Dispatcher：
        /// 拖动游戏窗口时每个像素都会进来一次，如果先排队再统一重排，
        /// 就得等 WPF 把 Normal 优先级的活（状态机刷日志等）干完，HUD 永远落后游戏一两帧。
        /// 显隐判定由前台切换事件负责（走 ScheduleUpdate），位置变化不影响显隐。
        /// 游戏窗口句柄用 _trackedHwnd（钩子就是绑在它上面的），省掉每次枚举进程窗口。
        /// </summary>
        private void FollowGameWindow()
        {
            if (_trackedHwnd == IntPtr.Zero) return;
            FollowGameWindow(_windowManager.GetClientScreenRect(_trackedHwnd));
        }

        private void FollowGameWindow(System.Drawing.Rectangle client)
        {
            if (client.Width <= 0 || client.Height <= 0) return;
            if (_hudWindow == null) return;

            // 拖拽 / 缩放期间不做任何位置同步：HUD 本来就是透明的，
            // 每帧 SetWindowPos 只会白白消耗 CPU，还会和游戏的重绘抢时序
            if (_gameWindowDragging) return;

            // 统一窗口铺满客户区：窗口尺寸 = 客户区，窗口位置 = 客户区左上角。
            // 拖动时客户区尺寸不变，就只平移；缩放时才补一次 Resize
            var hwnd = new WindowInteropHelper(_hudWindow).Handle;
            if (hwnd != IntPtr.Zero)
            {
                if (_hudWindowSize.Width != client.Width || _hudWindowSize.Height != client.Height)
                {
                    _hudWindowSize = new System.Drawing.Size(client.Width, client.Height);
                    _windowManager.ResizeWindow(hwnd, client.Width, client.Height);
                }

                _windowManager.MoveWindow(hwnd, client.X, client.Y);
            }

            // 地图面板已经跟着统一窗口平移，独立的标点 HUD 也要同步贴到面板下方
            _waypointHudWindow?.UpdatePlacement();

            // 输入框相对客户区的偏移是固定的：窗口内部控件不需要跟着拖动重排。
            // 这里的 SetAnchor 在坐标没变时会立刻返回，等于零开销
            if (!_hasInputOffset || _loginInputRect.Width <= 0 || _loginInputRect.Height <= 0) return;

            _hudWindow.AccountHud.SetAnchor(new System.Drawing.Rectangle(
                _loginInputOffset.X, _loginInputOffset.Y,
                _loginInputRect.Width, _loginInputRect.Height));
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
            _gameWindowDragging = true;

            // 拖动游戏窗口期间地图面板也在动，标点 HUD 先收起，松手后重新按 V 唤出
            _waypointHudWindow?.HideImmediate();

            if (_hudWindow != null)
                _hudWindow.Opacity = 0;
        }

        /// <summary>
        /// 游戏窗口拖动 / 缩放结束（EVENT_SYSTEM_MOVESIZEEND，UI 线程回调）：
        /// 先把窗口瞬间挪到最终位置，再恢复透明度 —— 用户看到的就是「松手即贴好」。
        /// </summary>
        private void OnGameWindowMoveEnded()
        {
            _gameWindowDragging = false;

            if (_hudWindow == null) return;

            // 先用 _trackedHwnd 直接读客户区挪到位，比 FindWindow 枚举一遍快
            FollowGameWindow();
            // 缩放会改变客户区尺寸，显隐（以及鼠标穿透）也跟着刷新一次
            UpdateHudPositions();

            _hudWindow.Opacity = 1;
        }

        /// <summary>
        /// 收到窗口事件后的完整判定请求：只置一个标志位再排队，
        /// 拖动窗口时一帧内触发几十次也只会真正重排一次。
        /// 回调本身在 UI 线程（OUTOFCONTEXT 跟着安装线程走），这里只做合并。
        ///
        /// 优先级用 Send（最高）：以前用 Render，拖动时如果状态机在刷日志（Normal）、
        /// 绑定（DataBind）有活，重排就会被一直往后推，表现就是「悬浮窗跟不上游戏窗口」。
        /// 位置跟随已经在 FollowGameWindow（位置事件回调）里同步做完了，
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

            // 识别不到坐标超过 1 秒：收起地图，不再把上一帧的画面一直挂着。
            // 只在游戏前台时判：用户把焦点放到 HUD（标点窗口 / 布局编辑）时识别本来就会暂停，
            // 这时候不能把地图收掉，否则一交互地图和标点列表就一起消失
            bool gameForeground = _trackedHwnd != IntPtr.Zero
                && _windowManager.IsForeground(_trackedHwnd);
            bool coordinateFresh = !gameForeground
                || Environment.TickCount64 - Interlocked.Read(ref _lastCoordFoundAt) <= MapStaleMs;

            var target = ((_activeMap.HasData && coordinateFresh) || IsLogEditMode)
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

            var gameHwnd = _trackedHwnd != IntPtr.Zero
                ? _trackedHwnd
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
            var gameHwnd = _trackedHwnd != IntPtr.Zero
                ? _trackedHwnd
                : _windowManager.FindWindow(GameProcessName);
            if (gameHwnd == IntPtr.Zero) return false;
            if (_windowManager.IsWindowMinimized(gameHwnd)) return false;

            return _windowManager.IsForeground(gameHwnd)
                || _windowManager.IsForegroundExempt()
                || IsLogEditMode;
        }

        /// <summary>
        /// 把监听挂到指定游戏窗口上（传 IntPtr.Zero 表示先摘钩子等它重新出现）。
        /// </summary>
        private void TrackWindow(IntPtr gameHwnd)
        {
            _trackedHwnd = gameHwnd;

            // 句柄变了（游戏重启 / 换了窗口）：上一次的拖拽状态作废。
            // 否则万一 MOVESIZEEND 没收到（拖拽中游戏被关掉），HUD 会一直停在透明状态
            if (_gameWindowDragging)
            {
                _gameWindowDragging = false;
                if (_hudWindow != null) _hudWindow.Opacity = 1;
            }

            // 只在句柄变化时记一条细节日志（只落文件）：验证「到底绑到了哪个窗口」时用
            _logService.Detail("HUD", $"绑定游戏窗口：句柄={gameHwnd}");

            if (gameHwnd == IntPtr.Zero)
            {
                _windowManager.StopWindowTracking();
                return;
            }

            // 位置变化 → 只做纯 Win32 平移；前台切换 → 排一次完整判定（显隐由它收口）
            _windowManager.StartWindowTracking(gameHwnd, FollowGameWindow, ScheduleUpdate);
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
                    || _trackedHwnd == IntPtr.Zero
                    || (!_windowManager.IsForeground(_trackedHwnd) && !_windowManager.IsForegroundExempt()))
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

                if (_hudWindow.MapHud.Visibility == Visibility.Visible)
                    _waypointHudWindow?.UpdatePlacement();
                else
                    _waypointHudWindow?.HideIfIdle();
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
                        // 只识别前台实例：后台窗口不截图、不 OCR，坐标数据也不会串到别的窗口
                        GameInstance? instance = _instanceManager.ActiveInstance;
                        var coord = instance == null
                            ? new CoordinateResult()
                            : _coordRecognizer.Recognize(instance.Hwnd);

                        if (instance != null && coord.IsFound)
                        {
                            // 记录识别成功的时间：地图显隐按它判断坐标是否新鲜
                            Interlocked.Exchange(ref _lastCoordFoundAt, Environment.TickCount64);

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
