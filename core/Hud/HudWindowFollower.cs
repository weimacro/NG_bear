using NG_bear.core.Logging;
using NG_bear.core.Window;
using System;
using System.Drawing;

namespace NG_bear.core.Hud
{
    /// <summary>
    /// 游戏窗口跟随：把统一 HUD 窗口平移 / 撑满到游戏客户区。
    /// 这里只管「窗口怎么跟」，不决定 HUD 什么时候显示：
    ///   - 负责 WinEventHook 的挂载、跟踪句柄切换、拖动状态；
    ///   - 位置同步纯 Win32（MoveWindow / ResizeWindow），不碰 WPF 属性；
    ///   - 移动完成后抛 <see cref="Moved"/>，由 HudManager 接着摆标点窗口 / 账号 HUD。
    /// </summary>
    public class HudWindowFollower
    {
        private readonly IWindowManager _windowManager;
        private readonly ILogService _logService;
        private readonly Func<IntPtr> _hudHwndProvider;

        private IntPtr _trackedHwnd = IntPtr.Zero;
        private Size _hudWindowSize = Size.Empty;
        private bool _dragging;
        private bool _started;

        /// <summary>统一窗口已经挪到位（参数是游戏客户区物理像素矩形）</summary>
        public event Action<Rectangle>? Moved;

        /// <summary>前台窗口切换（切走 / 切回游戏），由 HudManager 重新判定显隐</summary>
        public event Action? ForegroundChanged;

        /// <summary>游戏窗口开始被拖动 / 缩放：HUD 在这段时间里隐身</summary>
        public event Action? DragStarted;

        /// <summary>拖动 / 缩放结束：HUD 已经挪到最终位置</summary>
        public event Action? DragEnded;

        /// <summary>跟踪句柄变化时上一次的拖拽状态作废（防止 HUD 一直停在透明状态）</summary>
        public event Action? DragCancelled;

        public HudWindowFollower(
            IWindowManager windowManager,
            ILogService logService,
            Func<IntPtr> hudHwndProvider)
        {
            _windowManager = windowManager;
            _logService = logService;
            _hudHwndProvider = hudHwndProvider;
        }

        public IntPtr TrackedHwnd => _trackedHwnd;

        public bool IsDragging => _dragging;

        public void Start()
        {
            if (_started) return;

            _started = true;
            _windowManager.GameWindowMoveStarted += OnGameWindowMoveStarted;
            _windowManager.GameWindowMoveEnded += OnGameWindowMoveEnded;
        }

        public void Stop()
        {
            if (_started)
            {
                _windowManager.GameWindowMoveStarted -= OnGameWindowMoveStarted;
                _windowManager.GameWindowMoveEnded -= OnGameWindowMoveEnded;
                _started = false;
            }

            _windowManager.StopWindowTracking();
            _trackedHwnd = IntPtr.Zero;
            _dragging = false;
        }

        /// <summary>
        /// 把监听挂到指定游戏窗口上（传 IntPtr.Zero 表示先摘钩子等它重新出现）。
        /// </summary>
        public void Track(IntPtr gameHwnd)
        {
            _trackedHwnd = gameHwnd;

            // 句柄变了（游戏重启 / 换了窗口）：上一次的拖拽状态作废。
            // 否则万一 MOVESIZEEND 没收到（拖拽中游戏被关掉），HUD 会一直停在透明状态
            if (_dragging)
            {
                _dragging = false;
                DragCancelled?.Invoke();
            }

            // 只在句柄变化时记一条细节日志（只落文件）：验证「到底绑到了哪个窗口」时用
            _logService.Detail("HUD", $"绑定游戏窗口：句柄={gameHwnd}");

            if (gameHwnd == IntPtr.Zero)
            {
                _windowManager.StopWindowTracking();
                return;
            }

            // 位置变化 → 只做纯 Win32 平移；前台切换 → 交回 HudManager 排一次完整判定
            _windowManager.StartWindowTracking(
                gameHwnd,
                Follow,
                () => ForegroundChanged?.Invoke());
        }

        /// <summary>统一窗口重建后尺寸缓存作废：下一次跟随必须补一次 Resize</summary>
        public void ResetSizeCache() => _hudWindowSize = Size.Empty;

        public void Follow()
        {
            if (_trackedHwnd == IntPtr.Zero) return;
            Follow(_windowManager.GetClientScreenRect(_trackedHwnd));
        }

        public void Follow(Rectangle client)
        {
            if (client.Width <= 0 || client.Height <= 0) return;

            // 拖拽 / 缩放期间不做任何位置同步：HUD 本来就是透明的，
            // 每帧 SetWindowPos 只会白白消耗 CPU，还会和游戏的重绘抢时序
            if (_dragging) return;

            // 统一窗口铺满客户区：窗口尺寸 = 客户区，窗口位置 = 客户区左上角。
            // 拖动时客户区尺寸不变，就只平移；缩放时才补一次 Resize
            IntPtr hwnd = _hudHwndProvider();
            if (hwnd != IntPtr.Zero)
            {
                if (_hudWindowSize.Width != client.Width || _hudWindowSize.Height != client.Height)
                {
                    _hudWindowSize = new Size(client.Width, client.Height);
                    _windowManager.ResizeWindow(hwnd, client.Width, client.Height);
                }

                _windowManager.MoveWindow(hwnd, client.X, client.Y);
            }

            Moved?.Invoke(client);
        }

        private void OnGameWindowMoveStarted()
        {
            _dragging = true;
            DragStarted?.Invoke();
        }

        private void OnGameWindowMoveEnded()
        {
            _dragging = false;

            // 先用跟踪句柄直接读客户区挪到位，比 FindWindow 枚举一遍快
            Follow();
            DragEnded?.Invoke();
        }
    }
}
