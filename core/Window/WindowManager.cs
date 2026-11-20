using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace NG_bear.core.Window
{
    public class WindowManager : IWindowManager
    {
        // ===== P/Invoke 声明 =====
        // 枚举所有顶层窗口。每找到一个窗口，就回调一次 lpEnumFunc。
        // 回调返回 false 表示停止枚举。
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        // 获取窗口所属的进程 ID
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        // 判断窗口是否可见
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        // 获取窗口类名：同一个进程里可能同时存在游戏主窗口和启动器界面，靠它区分
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        // 获取窗口矩形（含标题栏和边框）
        [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
        private static extern bool GetWindowRectNative(IntPtr hWnd, out RECT lpRect);

        // 获取客户区矩形（不含标题栏和边框），坐标是相对于窗口左上角的
        [DllImport("user32.dll", EntryPoint = "GetClientRect")]
        private static extern bool GetClientRectNative(IntPtr hWnd, out RECT lpRect);

        // 客户区坐标 → 屏幕坐标
        [DllImport("user32.dll", EntryPoint = "ClientToScreen")]
        private static extern bool ClientToScreenNative(IntPtr hWnd, ref POINT lpPoint);

        // 获取当前前台窗口
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        // 把指定窗口切到前台
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        // 只要线程 ID、不需要进程 ID：第二个参数传 NULL
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        // 读取窗口样式（32 位值，所以用 LongW 版本，避免 x64 上的 LongPtr 差异）
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);

        // 修改窗口样式
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);

        // 改变窗口位置/尺寸/层级等
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        // 判断窗口是否已最小化
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        // 注册窗口事件回调（不注入目标进程，只在自己的消息队列里收通知）
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        // 注销窗口事件回调
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        // ===== 窗口样式常量 =====
        // 扩展样式
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;   // 从 Alt+Tab 隐藏
        private const int WS_EX_NOACTIVATE = 0x08000000;   // 永不激活（点了也不抢焦点）
        private const int WS_EX_TRANSPARENT = 0x00000020;  // 整窗鼠标穿透（点击落到下面的窗口）

        // WinEventHook 参数
        private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;  // 窗口位置/大小变化
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;      // 前台窗口切换
        private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;   // 开始拖动 / 缩放窗口
        private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;     // 结束拖动 / 缩放窗口
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;        // 不注入目标进程
        private const int OBJID_WINDOW = 0;                       // idObject = 0 表示「窗口本身」

        // SetWindowPos 标志位
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        // 跨线程移动时把请求投递到窗口线程的消息队列，不让调用方阻塞等待。
        // 同线程调用时系统直接同步处理，加了也没有副作用
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;

        // ===== Win32 结构体 =====
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        // ===== 状态字段 =====
        // 回调委托必须存成字段：只传给 SetWinEventHook 的话，托管侧没有强引用，
        // 委托被 GC 回收后系统再回调过来就是野指针。
        private WinEventDelegate? _winEventProc;
        private IntPtr _locationHook = IntPtr.Zero;    // 位置/大小变化（限定到目标进程）
        private IntPtr _foregroundHook = IntPtr.Zero;  // 前台切换（系统级，无进程过滤）
        private IntPtr _moveSizeHook = IntPtr.Zero;    // 拖动 / 缩放开始与结束（系统级）
        private IntPtr _trackedHwnd = IntPtr.Zero;     // 当前被跟踪的窗口

        /// <summary>被跟踪的游戏窗口开始被拖动 / 缩放</summary>
        public event Action? GameWindowMoveStarted;

        /// <summary>被跟踪的游戏窗口结束拖动 / 缩放</summary>
        public event Action? GameWindowMoveEnded;

        // 「前台豁免」窗口集合：会被 UI 线程增删、被状态机线程读取，所以用锁保护
        private readonly object _exemptLock = new object();
        private readonly HashSet<IntPtr> _foregroundExempt = new HashSet<IntPtr>();

        // ===== 接口实现 =====
        public IntPtr FindWindow(string processName)
        {
            // 去掉 .exe 后缀（Process.GetProcessesByName 不接受后缀）
            string name = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? processName.Substring(0, processName.Length - 4)
                : processName;

            Process[] processes = Process.GetProcessesByName(name);
            if (processes.Length == 0)
                return IntPtr.Zero;

            // 收集所有目标进程的 ID
            var targetPids = new HashSet<uint>();
            foreach (var p in processes)
            {
                targetPids.Add((uint)p.Id);
                p.Dispose();
            }

            // 一个游戏进程里会同时挂着好几个可见顶层窗口：游戏主窗口和启动器界面。
            // 以前取「第一个可见窗口」，启动器可见时就会绑到启动器上，后面截图、
            // 模板识别全在错的窗口里做，看起来就是「绑不上游戏」。
            // 现在只认 GameProfile.MainWindowClass 这一类，并在其中优先选没最小化、面积大的。
            // 一个类名都没命中时，退回「第一个可见窗口」，保证游戏换版本改了类名也不会彻底失效。
            IntPtr best = IntPtr.Zero;
            int bestScore = int.MinValue;
            IntPtr firstVisible = IntPtr.Zero;

            EnumWindows((hWnd, lParam) =>
            {
                GetWindowThreadProcessId(hWnd, out uint pid);
                if (!targetPids.Contains(pid) || !IsWindowVisible(hWnd))
                    return true;

                if (firstVisible == IntPtr.Zero)
                    firstVisible = hWnd;

                var className = new StringBuilder(256);
                GetClassNameW(hWnd, className, className.Capacity);
                if (!string.Equals(className.ToString(), GameProfile.MainWindowClass,
                        StringComparison.OrdinalIgnoreCase))
                    return true;

                bool minimized = IsIconic(hWnd);
                var rect = GetWindowRect(hWnd);

                // 类名对了但尺寸异常（0x0 之类）：说明还没初始化好，继续等下一帧
                if (!minimized && (rect.Width < 200 || rect.Height < 200))
                    return true;

                // 没最小化的更可用；同档再比面积
                int score = minimized
                    ? 0
                    : 10_000 + Math.Min(rect.Width * rect.Height / 1000, 9_000);

                if (score > bestScore)
                {
                    bestScore = score;
                    best = hWnd;
                }

                // 已经拿到「没最小化的游戏主窗口」：不可能有更好的了，停止枚举
                return minimized;
            }, IntPtr.Zero);

            return best != IntPtr.Zero ? best : firstVisible;
        }

        public IReadOnlyList<IntPtr> GetAllGameWindows()
        {
            string name = GameProfile.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? GameProfile.ProcessName.Substring(0, GameProfile.ProcessName.Length - 4)
                : GameProfile.ProcessName;

            var targetPids = new HashSet<uint>();
            Process[] processes = Process.GetProcessesByName(name);
            foreach (var p in processes)
            {
                targetPids.Add((uint)p.Id);
                // 多开扫描每 2 秒跑一次：Process 句柄必须立刻释放，别等终结器
                p.Dispose();
            }

            var result = new List<IntPtr>();
            if (targetPids.Count == 0) return result;

            EnumWindows((hWnd, lParam) =>
            {
                GetWindowThreadProcessId(hWnd, out uint pid);
                if (!targetPids.Contains(pid) || !IsWindowVisible(hWnd))
                    return true;

                var className = new StringBuilder(256);
                GetClassNameW(hWnd, className, className.Capacity);

                // 只认游戏主窗口类名：同一进程里还有启动器的 CEF 窗口，不能算一个「游戏实例」
                if (!string.Equals(className.ToString(), GameProfile.MainWindowClass,
                        StringComparison.OrdinalIgnoreCase))
                    return true;

                result.Add(hWnd);
                return true;
            }, IntPtr.Zero);

            return result;
        }

        public bool IsForeground(IntPtr hwnd)
        {
            return GetForegroundWindow() == hwnd;
        }

        public void RegisterForegroundExempt(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            lock (_exemptLock) { _foregroundExempt.Add(hwnd); }
        }

        public void UnregisterForegroundExempt(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            lock (_exemptLock) { _foregroundExempt.Remove(hwnd); }
        }

        public bool IsForegroundExempt()
        {
            IntPtr foreground = GetForegroundWindow();

            // 前台为空是窗口切换过程中的瞬时状态（激活 / 去掉活动样式时都会出现一帧）。
            // 这不能当成「用户切到别的程序」：算成豁免，HUD 就不会因为这一帧先藏再显示，
            // 反复点 HUD 按钮时也就不会闪
            if (foreground == IntPtr.Zero) return true;

            lock (_exemptLock) { return _foregroundExempt.Contains(foreground); }
        }

        public bool Activate(IntPtr hwnd)
        {
            return SetForegroundWindow(hwnd);
        }

        public Rectangle GetWindowRect(IntPtr hwnd)
        {
            if (GetWindowRectNative(hwnd, out RECT rect))
            {
                return new Rectangle(
                    rect.Left, rect.Top,
                    rect.Right - rect.Left,
                    rect.Bottom - rect.Top);
            }
            return Rectangle.Empty;
        }

        public Rectangle GetClientScreenRect(IntPtr hwnd)
        {
            if (!GetClientRectNative(hwnd, out RECT clientRect))
                return Rectangle.Empty;

            // 客户区左上角在客户区坐标系里永远是 (0, 0)
            // 转到屏幕坐标后，就是客户区在屏幕上的左上角
            POINT topLeft = new POINT { X = 0, Y = 0 };
            ClientToScreenNative(hwnd, ref topLeft);

            return new Rectangle(
                topLeft.X, topLeft.Y,
                clientRect.Right - clientRect.Left,
                clientRect.Bottom - clientRect.Top);
        }

        public void SetHudStyles(IntPtr hwnd)
        {
            // WS_EX_TOOLWINDOW —— 从 Alt+Tab 列表里去掉，这个样式一直保留。
            // WS_EX_NOACTIVATE 不在这里设置：它需要随「列表模式 / 编辑模式」动态开关，
            // 由 SetNoActivate 单独控制。
            // WS_EX_LAYERED（0x00080000）一律不碰：顶层 HUD 走 AllowsTransparency（逐像素透明），
            // 它自带分层样式，清掉的话整个窗口会变成不透明黑块。
            int exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
            exStyle |= WS_EX_TOOLWINDOW;
            SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);
        }

        public void SetNoActivate(IntPtr hwnd, bool enabled)
        {
            // 加/去掉 WS_EX_NOACTIVATE：
            //   加上后鼠标点 HUD 时它照常收到鼠标事件，但键盘焦点留在原处，不会被 HUD 抢走。
            //   去掉后 HUD 才能被激活，内部 TextBox / PasswordBox 才能输入。
            int exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
            if (enabled)
                exStyle |= WS_EX_NOACTIVATE;
            else
                exStyle &= ~WS_EX_NOACTIVATE;
            SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);
        }

        public void SetClickThrough(IntPtr hwnd, bool enabled)
        {
            if (hwnd == IntPtr.Zero) return;

            // WS_EX_TRANSPARENT 是整窗生效的：鼠标命中测试直接跳过这个窗口，
            // 点击落到下面的游戏窗口。这是唯一能跨进程生效的穿透方式
            // （WM_NCHITTEST 返回 HTTRANSPARENT 只对同线程窗口有效）。
            // WS_EX_LAYERED 不动：AllowsTransparency 自带的分层样式清掉会变成黑块。
            int exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
            if (enabled)
                exStyle |= WS_EX_TRANSPARENT;
            else
                exStyle &= ~WS_EX_TRANSPARENT;
            SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);
        }

        public void ResizeWindow(IntPtr hwnd, int width, int height)
        {
            // 只改尺寸，不动位置、不改 Z 序、不激活（避免抢走游戏焦点）
            // ASYNCWINDOWPOS：调用线程和窗口线程不一致时只投递不等待，
            // 移动指令能插到窗口线程消息队列里，不会被调用方的重绘拖住
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, width, height,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        }

        public void MoveWindow(IntPtr hwnd, int x, int y)
        {
            // 只改位置，不动尺寸、不改 Z 序、不激活
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        }

        public void ForceFocusToWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;

            // SetFocus 只对「调用线程自己的窗口」或「已 attach 到调用线程的窗口」生效。
            // 跨进程时两个线程的输入队列是分开的，必须先 AttachThreadInput 临时连起来。
            uint currentThread = GetCurrentThreadId();
            uint targetThread = GetWindowThreadProcessId(hwnd, IntPtr.Zero);

            if (currentThread == targetThread)
            {
                // 同进程，直接 SetFocus
                SetFocus(hwnd);
                return;
            }

            AttachThreadInput(currentThread, targetThread, true);
            SetForegroundWindow(hwnd);
            SetFocus(hwnd);
            AttachThreadInput(currentThread, targetThread, false);
        }

        public void StartWindowTracking(IntPtr hwnd, Action onMoved, Action? onForegroundChanged = null)
        {
            if (hwnd == IntPtr.Zero || onMoved == null) return;

            // 换目标窗口前先把旧钩子摘干净，避免一个委托挂两份
            StopWindowTracking();
            _trackedHwnd = hwnd;

            _winEventProc = (hWinEventHook, eventType, target, idObject, idChild, dwEventThread, dwmsEventTime) =>
            {
                // 拖动 / 缩放开始与结束：只有被跟踪的那个窗口才通知
                if (eventType == EVENT_SYSTEM_MOVESIZESTART)
                {
                    if (target == _trackedHwnd) GameWindowMoveStarted?.Invoke();
                    return;
                }

                if (eventType == EVENT_SYSTEM_MOVESIZEEND)
                {
                    if (target == _trackedHwnd) GameWindowMoveEnded?.Invoke();
                    return;
                }

                // 前台切换单独走一个回调：游戏是否在前台直接决定 HUD 显不显示，
                // 需要重新做一次完整的显隐判定；而位置变化只做平移，两者开销差很多
                if (eventType == EVENT_SYSTEM_FOREGROUND)
                {
                    (onForegroundChanged ?? onMoved)();
                    return;
                }

                // 位置/大小变化也会被子控件（编辑框、按钮）触发，
                // 只有 idObject == OBJID_WINDOW 且 idChild == 0 才是窗口本身
                if (target == _trackedHwnd && idObject == OBJID_WINDOW && idChild == 0)
                    onMoved();
            };

            // 位置/大小变化：idProcess 限定到游戏进程，其它进程的移动一概收不到
            GetWindowThreadProcessId(hwnd, out uint pid);
            _locationHook = SetWinEventHook(
                EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero, _winEventProc, pid, 0, WINEVENT_OUTOFCONTEXT);

            // 前台切换：切换后的前台窗口属于别的进程，所以只能监听系统级事件
            _foregroundHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);

            // 拖动 / 缩放开始与结束：也是系统级事件（被拖的是别的进程的窗口），
            // 回调里再用 _trackedHwnd 过滤成「只关心游戏窗口」
            _moveSizeHook = SetWinEventHook(
                EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND,
                IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        }

        public void StopWindowTracking()
        {
            if (_locationHook != IntPtr.Zero)
            {
                UnhookWinEvent(_locationHook);
                _locationHook = IntPtr.Zero;
            }

            if (_foregroundHook != IntPtr.Zero)
            {
                UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }

            if (_moveSizeHook != IntPtr.Zero)
            {
                UnhookWinEvent(_moveSizeHook);
                _moveSizeHook = IntPtr.Zero;
            }

            _winEventProc = null;
            _trackedHwnd = IntPtr.Zero;
        }

        public bool IsWindowMinimized(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && IsIconic(hwnd);
        }
    }
}