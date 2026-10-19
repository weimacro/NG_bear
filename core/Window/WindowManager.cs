using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;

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

        // 把 hWndChild 挂到 hWndNewParent 下面。返回值是「原来的父窗口」，
        // 原来没有父窗口时，即使调用成功也返回 NULL，不能用返回值判断成败。
        [DllImport("user32.dll", EntryPoint = "SetParent")]
        private static extern IntPtr SetParentNative(IntPtr hWndChild, IntPtr hWndNewParent);

        // 获取指定窗口的父窗口
        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hWnd);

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
        private const int GWL_STYLE = -16;
        private const int WS_CHILD = 0x40000000;
        private const int WS_POPUP = unchecked((int)0x80000000);

        // 扩展样式
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;   // 从 Alt+Tab 隐藏
        private const int WS_EX_NOACTIVATE = 0x08000000;   // 永不激活（点了也不抢焦点）
        private const int WS_EX_TRANSPARENT = 0x00000020;  // 鼠标穿透（点击落到下面的窗口上）

        // WinEventHook 参数
        private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;  // 窗口位置/大小变化
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;      // 前台窗口切换
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;        // 不注入目标进程
        private const int OBJID_WINDOW = 0;                       // idObject = 0 表示「窗口本身」

        // SetWindowPos 标志位
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;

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
        private IntPtr _trackedHwnd = IntPtr.Zero;     // 当前被跟踪的窗口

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
                targetPids.Add((uint)p.Id);

            IntPtr result = IntPtr.Zero;

            // 枚举所有顶层窗口，找到属于目标进程的第一个可见窗口
            EnumWindows((hWnd, lParam) =>
            {
                GetWindowThreadProcessId(hWnd, out uint pid);
                if (targetPids.Contains(pid) && IsWindowVisible(hWnd))
                {
                    result = hWnd;
                    return false; // 找到了，停止枚举
                }
                return true; // 继续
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
            if (foreground == IntPtr.Zero) return false;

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

        public Point ClientToScreen(IntPtr hwnd, Point clientPoint)
        {
            POINT point = new POINT { X = clientPoint.X, Y = clientPoint.Y };
            ClientToScreenNative(hwnd, ref point);
            return new Point(point.X, point.Y);
        }

        public bool SetParent(IntPtr childHwnd, IntPtr parentHwnd)
        {
            if (childHwnd == IntPtr.Zero || parentHwnd == IntPtr.Zero)
                return false;

            // 1. 样式必须先改：把「顶层弹出窗口」换成「子窗口」。
            //    只调 SetParent 而不改样式的话，子窗口只是被父窗口「拥有」，
            //    父窗口移动、缩放、最小化时它不会自动跟随，达不到 HUD 的效果。
            int style = GetWindowLongW(childHwnd, GWL_STYLE);
            style = (style & ~WS_POPUP) | WS_CHILD;
            SetWindowLongW(childHwnd, GWL_STYLE, style);

            // 2. 真正挂到父窗口下面（这一步之后用它来验证结果）
            SetParentNative(childHwnd, parentHwnd);

            // 3. 样式变更需要 SWP_FRAMECHANGED 才会生效。
            //    成为子窗口后，坐标是相对父窗口客户区的，这里放到客户区左上角 (10, 10)
            SetWindowPos(childHwnd, IntPtr.Zero, 10, 10, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);

            // 4. SetParent 的返回值是「原来的父窗口」，原来没有父窗口时即使成功也是 NULL，
            //    所以用 GetParent 判断是否真的挂上去了
            return GetParent(childHwnd) == parentHwnd;
        }

        public void HideFromAltTab(IntPtr hwnd)
        {
            // ShowInTaskbar="False" 只隐藏任务栏图标，Alt+Tab 列表不受它影响，
            // 必须加上 WS_EX_TOOLWINDOW 扩展样式才能真正从 Alt+Tab 里去掉
            int exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
            SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW);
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

        public void ResizeWindow(IntPtr hwnd, int width, int height)
        {
            // 只改尺寸，不动位置、不改 Z 序、不激活（避免抢走游戏焦点）
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, width, height,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        public void MoveWindow(IntPtr hwnd, int x, int y)
        {
            // 只改位置，不动尺寸、不改 Z 序、不激活
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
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

        public void StartWindowTracking(IntPtr hwnd, Action onMoved)
        {
            if (hwnd == IntPtr.Zero || onMoved == null) return;

            // 换目标窗口前先把旧钩子摘干净，避免一个委托挂两份
            StopWindowTracking();
            _trackedHwnd = hwnd;

            _winEventProc = (hWinEventHook, eventType, target, idObject, idChild, dwEventThread, dwmsEventTime) =>
            {
                // 前台切换也通知一次：游戏是否在前台直接决定 HUD 显不显示，
                // 而「切回游戏」时窗口位置并没有变，光靠 LOCATIONCHANGE 收不到。
                if (eventType == EVENT_SYSTEM_FOREGROUND)
                {
                    onMoved();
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

            _winEventProc = null;
            _trackedHwnd = IntPtr.Zero;
        }

        public bool IsWindowMinimized(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && IsIconic(hwnd);
        }

        public void SetClickThrough(IntPtr hwnd, bool enabled)
        {
            if (hwnd == IntPtr.Zero) return;

            // 加了 WS_EX_TRANSPARENT 后，命中测试会跳过这个窗口，
            // 鼠标消息直接交给它下面的窗口（游戏还能正常点）
            int exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
            if (enabled)
                exStyle |= WS_EX_TRANSPARENT;
            else
                exStyle &= ~WS_EX_TRANSPARENT;
            SetWindowLongW(hwnd, GWL_EXSTYLE, exStyle);
        }
    }
}