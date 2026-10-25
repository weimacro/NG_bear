using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace NG_bear.core.Input
{
    /// <summary>
    /// 切号期间临时锁住鼠标：用户手一动，光标不会被带走。
    ///
    /// 实现方式：在独立线程上装一个系统级低层鼠标钩子（WH_MOUSE_LL）。
    /// 钩子返回 1 表示吞掉该事件；我们用 SendInput 发出的事件带 INJECTED 标记，
    /// 钩子里放行，所以自己的点击/移动不受影响。
    ///
    /// 安全：到达保险时长会自动解锁；进程退出系统会自动摘钩子；重复解锁无害。
    /// </summary>
    public sealed class MouseLockService : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
        private const uint WM_QUIT = 0x0012;
        private const uint LLMHF_INJECTED = 0x00000001;
        private const uint PM_NOREMOVE = 0x0000;

        private static MouseLockService? s_instance;
        private static readonly LowLevelMouseProc s_proc = HookProc;

        private readonly object _gate = new();
        private readonly ManualResetEventSlim _ready = new(false);

        private Thread? _hookThread;
        private uint _hookThreadId;
        private IntPtr _hook;
        private Timer? _watchdog;
        private volatile bool _swallow;
        private bool _disposed;

        public MouseLockService()
        {
            s_instance = this;
            StartHookThread();
        }

        public bool IsLocked => _swallow;

        /// <summary>尝试上锁；钩子装不上时返回 false，调用方按普通流程继续</summary>
        public bool TryLock(int maxLockMs)
        {
            if (_disposed || _hook == IntPtr.Zero)
                return false;

            lock (_gate)
            {
                // 已经在锁定时也要按新时长重排保险：切号流程长，
                // 中途会续期，否则第二次输入时保修时长刚好到期，鼠标又能被用户动了
                _swallow = true;

                // 保险：即使调用方忘了 Unlock，最多 maxLockMs 也会把鼠标还给用户
                _watchdog?.Dispose();
                _watchdog = new Timer(_ =>
                {
                    if (!_swallow) return;
                    _swallow = false;
                    Debug.WriteLine("[MouseLock] 到达保险时长，自动把鼠标还给用户");
                }, null, Math.Max(200, maxLockMs), Timeout.Infinite);

                return true;
            }
        }

        public void Unlock()
        {
            lock (_gate)
            {
                _swallow = false;
                _watchdog?.Dispose();
                _watchdog = null;
            }
        }

        private void StartHookThread()
        {
            _hookThread = new Thread(HookThreadMain)
            {
                IsBackground = true,
                Name = "NGbear.MouseLock"
            };
            _hookThread.Start();

            // 等钩子装好再返回；装不上就当鼠标锁不可用
            _ready.Wait(1500);
        }

        private void HookThreadMain()
        {
            // 钩子线程里的异常不能影响主程序，最坏情况只是鼠标锁不可用
            try
            {
                _hookThreadId = GetCurrentThreadId();

                // 先建消息队列，PostThreadMessage 要求线程已有队列
                PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);

                _hook = SetWindowsHookEx(WH_MOUSE_LL, s_proc, GetModuleHandle(null), 0);
                _ready.Set();

                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }

                if (_hook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hook);
                    _hook = IntPtr.Zero;
                }
            }
            catch (Exception ex)
            {
                _ready.Set();
                Debug.WriteLine($"[MouseLock] 钩子线程异常退出（鼠标锁不可用）: {ex.Message}");
            }
        }

        private static IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && s_instance is { _swallow: true })
            {
                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);

                // 只看用户真实输入；带 INJECTED 的是我们自己模拟的，必须放行
                if ((data.flags & LLMHF_INJECTED) == 0)
                    return (IntPtr)1;
            }

            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Unlock();
            s_instance = null;

            if (_hookThreadId != 0)
                PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);

            try { _hookThread?.Join(1000); } catch { }
        }

        // ===== Win32 =====
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
            public uint lPrivate;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        // GetCurrentThreadId 在 kernel32 里，不是 user32
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);
    }
}
