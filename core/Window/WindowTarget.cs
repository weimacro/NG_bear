using System;
using System.Threading;

namespace NG_bear.core.Window
{
    /// <summary>
    /// 「现在该操作哪个游戏窗口」的唯一出口。
    ///
    /// 以前这个判断散落在 HudManager / AccountSwitcher / GameStateMachine 等 8 处，
    /// 各自用 `TrackedHwnd != 0 ? TrackedHwnd : FindWindow(...)`，多开时不同模块可能取到不同窗口
    /// （状态机看 A 窗口、坐标识别读 B 窗口、切号打进 C 窗口）。
    /// 现在统一为：跟踪句柄（HUD 跟随的那个）→ 前台实例句柄（多开）→ 按进程名查找兜底。
    /// </summary>
    public interface IWindowTarget
    {
        /// <summary>HUD 当前跟踪的游戏窗口（WinEventHook 绑定的那个）；未绑定时为 0。</summary>
        IntPtr Tracked { get; }

        /// <summary>跟踪窗口，没有则按进程名查找。读画面 / 判定前台都用它。</summary>
        IntPtr Current { get; }

        /// <summary>前台实例（多开时由 GameInstanceManager 提供），没有则退回 <see cref="Current"/>。发输入用它。</summary>
        IntPtr Active { get; }

        /// <summary>HUD 重新绑定跟踪窗口时写入。</summary>
        void SetTracked(IntPtr hwnd);

        /// <summary>前台实例变化时写入（0 表示没有前台实例）。</summary>
        void SetActive(IntPtr hwnd);
    }

    public sealed class WindowTarget : IWindowTarget
    {
        private readonly IWindowManager _windowManager;

        // IntPtr 用 long 存，便于 Volatile 读写（UI 线程写、识别线程读）
        private long _tracked;
        private long _active;

        public WindowTarget(IWindowManager windowManager)
        {
            _windowManager = windowManager;
        }

        public IntPtr Tracked => (IntPtr)Volatile.Read(ref _tracked);

        public IntPtr Current
        {
            get
            {
                IntPtr tracked = Tracked;
                return tracked != IntPtr.Zero
                    ? tracked
                    : _windowManager.FindWindow(GameProfile.ProcessName);
            }
        }

        public IntPtr Active
        {
            get
            {
                IntPtr active = (IntPtr)Volatile.Read(ref _active);
                return active != IntPtr.Zero ? active : Current;
            }
        }

        public void SetTracked(IntPtr hwnd) => Volatile.Write(ref _tracked, hwnd.ToInt64());

        public void SetActive(IntPtr hwnd) => Volatile.Write(ref _active, hwnd.ToInt64());
    }
}
