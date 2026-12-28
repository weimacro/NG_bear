using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace NG_bear.core.Window
{
    /// <summary>
    /// 启动时「打开哪个游戏窗口」的选择逻辑。
    ///
    /// 规则（用户需求）：
    ///   1. 游戏只开了一个 → 就选它；
    ///   2. 多开 → 选**最近打开**的窗口（按进程启动时间比较）；
    ///   3. 拿不到启动时间（权限不足 / 进程已退出）→ 退化为「任意一个」。
    ///
    /// 选择规则本身是纯函数（<see cref="PickMostRecent"/>），方便单测；
    /// 窗口枚举与进程启动时间查询在 <see cref="FindMostRecentOpenWindow"/> 里做。
    /// </summary>
    public static class GameWindowSelector
    {
        /// <summary>纯选择逻辑：从「窗口 + 启动时间」列表里选最近打开的；空列表返回 Zero。</summary>
        public static IntPtr PickMostRecent(IReadOnlyList<(IntPtr Hwnd, DateTime? StartedAt)> windows)
        {
            if (windows.Count == 0) return IntPtr.Zero;
            if (windows.Count == 1) return windows[0].Hwnd;

            IntPtr best = IntPtr.Zero;
            DateTime bestStartedAt = DateTime.MinValue;

            foreach ((IntPtr hwnd, DateTime? startedAt) in windows)
            {
                if (startedAt == null) continue;

                if (startedAt.Value > bestStartedAt)
                {
                    bestStartedAt = startedAt.Value;
                    best = hwnd;
                }
            }

            // 全部拿不到启动时间：按需求退化，任意返回一个
            return best != IntPtr.Zero ? best : windows[0].Hwnd;
        }

        /// <summary>启动独立任务前是否需要让用户选择目标窗口：多开才询问，单开直接用。</summary>
        public static bool RequiresChoice(int windowCount) => windowCount > 1;

        /// <summary>窗口选择框的默认选中项：优先当前前台实例，其次第一个；空列表返回 -1。</summary>
        public static int PickDefaultIndex(IReadOnlyList<IntPtr> windows, IntPtr preferred)
        {
            if (windows.Count == 0) return -1;

            for (int i = 0; i < windows.Count; i++)
            {
                if (windows[i] == preferred) return i;
            }

            return 0;
        }

        /// <summary>查询「当前已打开」的游戏窗口里最近打开的那个；没开游戏返回 IntPtr.Zero。</summary>
        public static IntPtr FindMostRecentOpenWindow(IWindowManager windowManager)
        {
            IReadOnlyList<IntPtr> windows = windowManager.GetAllGameWindows();
            if (windows.Count == 0) return IntPtr.Zero;
            if (windows.Count == 1) return windows[0];

            var withStartTime = new List<(IntPtr Hwnd, DateTime? StartedAt)>(windows.Count);
            foreach (IntPtr hwnd in windows)
                withStartTime.Add((hwnd, TryGetProcessStartTime(hwnd)));

            return PickMostRecent(withStartTime);
        }

        /// <summary>窗口所属进程的启动时间；取不到时返回 null（不能因此让启动失败）。</summary>
        private static DateTime? TryGetProcessStartTime(IntPtr hwnd)
        {
            try
            {
                Platform.NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0) return null;

                using Process process = Process.GetProcessById((int)pid);
                return process.StartTime;
            }
            catch
            {
                // 权限不足 / 进程刚好退出：由调用方退化为「任意一个窗口」
                return null;
            }
        }
    }
}
