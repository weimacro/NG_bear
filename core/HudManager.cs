using NG_bear.core.Logging;
using NG_bear.core.StateMachine;
using NG_bear.core.Window;
using NG_bear.ViewModels;
using NG_bear.Views;
using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NG_bear.core
{
    public class HudManager : IDisposable
    {
        private const string GameProcessName = "netcraft.exe";

        // ===== HUD 布局参数（单位：物理像素，与 Win32 MoveWindow 的坐标系一致）=====
        private const int LogHudWidth = 380;
        private const int LogHudHeight = 200;
        private const int LogHudMargin = 10;     // 日志 HUD 与客户区左/下边缘的间距

        // 账号 HUD 的水平锚点比例：捕获画面中心（0.5）向左偏移 15%、再向右偏移 6%，
        // 列表模式窗口的右边缘落在这个位置；垂直方向在捕获画面里居中
        private const double AccountHudAnchorRatio = 0.5 - 0.15 + 0.06;

        // 看门狗间隔：WinEventHook 只能监听「已经存在」的窗口，
        // 游戏在辅助启动之后才打开时收不到任何事件，只能靠它兜底发现
        private const int TrackWatchdogIntervalMs = 1000;

        private readonly ILoginStateMachine _stateMachine;
        private readonly HudViewModel _viewModel;
        private readonly IWindowManager _windowManager;
        private readonly ILogService _logService;

        private HudWindow? _hudWindow;
        private LogHudWindow? _logHudWindow;

        // 当前已被 WinEventHook 跟踪的游戏窗口；句柄变了（游戏重启）要重挂
        private IntPtr _trackedHwnd = IntPtr.Zero;

        // 位置更新合并开关：拖动游戏窗口时 LOCATIONCHANGE 几乎每个像素触发一次，
        // 这里保证一个消息泵周期内最多重排一次
        private bool _updatePending;

        private DispatcherTimer? _trackWatchdog;

        public HudManager(
            ILoginStateMachine stateMachine,
            HudViewModel viewModel,
            IWindowManager windowManager,
            ILogService logService)
        {
            _stateMachine = stateMachine;
            _viewModel = viewModel;
            _windowManager = windowManager;
            _logService = logService;
        }

        public void Start()
        {
            // 订阅状态机事件
            _stateMachine.LoginStateChanged += OnLoginStateChanged;
            // 启动状态机循环
            _stateMachine.Start();

            // 日志 HUD 常驻：辅助一启动就创建，显隐和位置全部交给 UpdateHudPositions。
            // Start 由主界面按钮在 UI 线程调用，WinEventHook 必须装在 UI 线程才收得到回调
            CreateLogHud();
            UpdateHudPositions();
            StartWatchdog();

            _logService.Info("HUD", "已启动");
        }

        public void Stop()
        {
            // 先退订再停状态机：避免正在跑的那一轮循环在停止瞬间又广播一次事件
            _stateMachine.LoginStateChanged -= OnLoginStateChanged;
            _stateMachine.Stop();

            StopWatchdog();
            // 先摘钩子再关窗口：否则最后一次位置回调可能落在已经关闭的窗口上
            _windowManager.StopWindowTracking();
            _trackedHwnd = IntPtr.Zero;

            CloseHud();
            CloseLogHud();
            _logService.Info("HUD", "已停止");
        }

        private void OnLoginStateChanged(bool isLogin)
        {
            // 状态机在后台线程触发事件，更新 UI 必须切回 UI 线程
            Application.Current.Dispatcher.Invoke(() =>
            {
                if (isLogin)
                {
                    ShowHud();
                }
                else
                {
                    HideHud();
                }

                // 状态每轮转一次就对一遍句柄和位置：游戏重启后旧句柄收不到任何事件
                UpdateHudPositions();
            });
        }

        // ===== 账号 HUD（状态机控制显隐，顶层透明窗口，位置在客户区左上角）=====
        private void ShowHud()
        {
            // 游戏窗口没了就不用显示
            if (_windowManager.FindWindow(GameProcessName) == IntPtr.Zero) return;

            if (_hudWindow == null)
                CreateHudWindow();
            if (_hudWindow == null) return;

            // 先定位再显示：避免窗口在默认位置闪一下
            UpdateHudPositions();

            if (!_hudWindow.IsVisible)
            {
                _hudWindow.Show();
                _logService.Info("HUD", "显示");
            }
        }

        /// <summary>
        /// 创建账号 HUD：顶层、逐像素透明、列表模式下不抢焦点。
        /// 创建后立刻登记「前台豁免」——点它会让自己成为前台窗口，
        /// 状态机必须把这当成「游戏仍在前台」，否则正在编辑的 HUD 会被自动隐藏。
        /// </summary>
        private void CreateHudWindow()
        {
            _hudWindow = new HudWindow(_viewModel, _windowManager);
            // 显示时不激活：减少「Show 的瞬间抢走游戏前台」的机会
            _hudWindow.ShowActivated = false;

            // WPF 窗口要先有 HWND 才能设置原生窗口样式，先 Show 一次再立刻藏起来；
            // 之后位置和显隐都由 UpdateHudPositions 统一接管
            _hudWindow.Show();
            _hudWindow.Hide();

            var hudHwnd = new WindowInteropHelper(_hudWindow).Handle;
            _windowManager.SetHudStyles(hudHwnd);        // 从 Alt+Tab 列表里去掉
            _windowManager.SetNoActivate(hudHwnd, true); // 列表模式：点了也不抢游戏焦点
            _windowManager.ResizeWindow(hudHwnd, (int)_viewModel.HudWidth, (int)_viewModel.HudHeight);
            _windowManager.RegisterForegroundExempt(hudHwnd);

            // 尺寸变了（进 / 出编辑模式）重算一次位置：左边缘虽然不动，
            // 但垂直居中依赖窗口高度，尺寸一变就得重新对齐
            _hudWindow.SizeChanged += (s, e) => ScheduleUpdate();
        }

        private void HideHud()
        {
            if (_hudWindow != null && _hudWindow.IsVisible)
            {
                // 如果处于编辑模式，强制退出（放弃未保存的修改）
                _viewModel.ForceExitEditMode();

                _hudWindow.Hide();
                _logService.Info("HUD", "隐藏");
            }
        }

        private void CloseHud()
        {
            if (_hudWindow == null) return;

            // 注销前台豁免：窗口关掉后它的句柄会被复用，留着会让别的窗口意外获得豁免
            var hudHwnd = new WindowInteropHelper(_hudWindow).Handle;
            if (hudHwnd != IntPtr.Zero)
                _windowManager.UnregisterForegroundExempt(hudHwnd);

            _hudWindow.Close();
            _hudWindow = null;
        }

        // ===== 日志 HUD（顶层透明窗口，WinEventHook 事件驱动跟随）=====

        /// <summary>
        /// 创建日志 HUD：顶层、逐像素透明、不抢焦点。
        /// 这里只 Show 一次拿到 HWND 设原生样式，随即藏起来，
        /// 位置和显隐全部由 UpdateHudPositions 决定（先定位再显示，避免闪一下）。
        /// </summary>
        private void CreateLogHud()
        {
            if (_logHudWindow != null) return;

            _logHudWindow = new LogHudWindow(_logService);
            // 显示时不激活：日志 HUD 常驻，不能抢走游戏的前台焦点
            _logHudWindow.ShowActivated = false;
            // WPF 窗口要先有 HWND，才能设置原生窗口样式
            _logHudWindow.Show();
            _logHudWindow.Hide();

            var hwnd = new WindowInteropHelper(_logHudWindow).Handle;
            _windowManager.SetHudStyles(hwnd);        // 从 Alt+Tab 列表里去掉
            _windowManager.SetNoActivate(hwnd, true); // 点了也不抢游戏焦点
            // 鼠标穿透：日志 HUD 不可点击，点击 / 滚轮直接落到下面的游戏窗口上
            _windowManager.SetClickThrough(hwnd, true);
        }

        /// <summary>
        /// 重新定位两个 HUD：账号 HUD 左侧固定、垂直居中（列表模式右边缘贴「捕获画面中心左移 15% 再右移 6%」），
        /// 日志 HUD 贴客户区左下角。
        /// 游戏没开 / 最小化 / 不在前台（前台也不是我们自己的 HUD）时把日志 HUD 藏起来，
        /// 避免它浮在别的程序上面；账号 HUD 的显隐由状态机决定，这里只负责摆位置。
        /// </summary>
        private void UpdateHudPositions()
        {
            if (_logHudWindow == null) return;

            var gameHwnd = _windowManager.FindWindow(GameProcessName);

            // 句柄变了（游戏刚启动 / 游戏重启）就重新挂钩子，否则收不到任何位置事件
            if (gameHwnd != _trackedHwnd)
                TrackWindow(gameHwnd);

            // 前台是我们的 HUD 时不能算「游戏不在前台」：用户正在 HUD 里点选 / 编辑，
            // 这时藏掉日志 HUD 也没意义（游戏画面本来就被 HUD 挡着）
            if (gameHwnd == IntPtr.Zero
                || _windowManager.IsWindowMinimized(gameHwnd)
                || (!_windowManager.IsForeground(gameHwnd) && !_windowManager.IsForegroundExempt()))
            {
                HideLogHud();
                return;
            }

            var client = _windowManager.GetClientScreenRect(gameHwnd);
            if (client.Width <= 0 || client.Height <= 0)
            {
                HideLogHud();
                return;
            }

            // 用 Win32 而不是 WPF 的 Left/Top：GetClientScreenRect 返回物理像素，
            // 而 WPF 的 Left/Top 是 DIP，在缩放显示器上直接赋值会错位

            // 日志 HUD：客户区左下角
            var logHwnd = new WindowInteropHelper(_logHudWindow).Handle;
            int logY = client.Y + client.Height - LogHudHeight - LogHudMargin;
            if (logY < client.Y + LogHudMargin) logY = client.Y + LogHudMargin; // 客户区太矮时贴顶

            _windowManager.ResizeWindow(logHwnd, LogHudWidth, LogHudHeight);
            _windowManager.MoveWindow(logHwnd, client.X + LogHudMargin, logY);

            if (!_logHudWindow.IsVisible)
                _logHudWindow.Show();

            // 账号 HUD：以左边缘定位（垂直方向居中），左侧固定、右侧向右展开。
            // 左边缘由「列表模式右边缘贴住锚点」换算而来：宽度取 HudViewModel.ListModeWidth，
            // 保证列表模式下右边缘正好落在锚点上；编辑模式窗口变宽时左边缘不动，
            // 多出来的编辑区向右侧展开，列表部分不会跟着往左跑
            if (_hudWindow != null)
            {
                var hudHwnd = new WindowInteropHelper(_hudWindow).Handle;
                if (hudHwnd != IntPtr.Zero)
                {
                    var hudRect = _windowManager.GetWindowRect(hudHwnd);
                    int anchorX = client.X + (int)(client.Width * AccountHudAnchorRatio);
                    int hudY = client.Y + (client.Height - hudRect.Height) / 2;

                    _windowManager.MoveWindow(hudHwnd, anchorX - (int)HudViewModel.ListModeWidth, hudY);
                }
            }
        }

        /// <summary>
        /// 收到窗口事件后的重排请求：只置一个标志位再排队，
        /// 拖动窗口时一帧内触发几十次也只会真正重排一次。
        /// 回调本身在 UI 线程（OUTOFCONTEXT 跟着安装线程走），这里只做合并。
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
                DispatcherPriority.Background);
        }

        private void HideLogHud()
        {
            if (_logHudWindow != null && _logHudWindow.IsVisible)
                _logHudWindow.Hide();
        }

        /// <summary>
        /// 把监听挂到指定游戏窗口上（传 IntPtr.Zero 表示先摘钩子等它重新出现）。
        /// </summary>
        private void TrackWindow(IntPtr gameHwnd)
        {
            _trackedHwnd = gameHwnd;

            if (gameHwnd == IntPtr.Zero)
            {
                _windowManager.StopWindowTracking();
                return;
            }

            _windowManager.StartWindowTracking(gameHwnd, ScheduleUpdate);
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
                // HUD 在前台（用户正在编辑）时不走动：这不是「游戏丢了」，位置变化仍由钩子事件推送
                if (_trackedHwnd == IntPtr.Zero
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

        private void CloseLogHud()
        {
            if (_logHudWindow != null)
            {
                _logHudWindow.Close();
                _logHudWindow = null;
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
