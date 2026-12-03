using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.core.Window
{
    /// <summary>一个可被捕获的顶层窗口（标题 + 进程名 + 句柄）。</summary>
    public sealed record CaptureWindowEntry(IntPtr Handle, string Title, string ProcessName)
    {
        public string DisplayName => $"{Title}  ·  {ProcessName}";
    }

    /// <summary>
    /// 枚举当前可见、带标题的顶层窗口，供「测试图像捕获」选择目标。
    /// 不进入 IWindowManager：这是纯查询工具，不影响游戏窗口查找逻辑。
    /// </summary>
    public static class VisibleWindowCatalog
    {
        public static IReadOnlyList<CaptureWindowEntry> GetVisibleWindows()
        {
            uint currentPid = (uint)Environment.ProcessId;
            var result = new List<CaptureWindowEntry>();

            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd)) return true;

                GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid == currentPid) return true;

                int length = GetWindowTextLengthW(hWnd);
                if (length <= 0) return true;

                var title = new StringBuilder(length + 2);
                GetWindowTextW(hWnd, title, title.Capacity);
                string text = title.ToString().Trim();
                if (text.Length == 0) return true;

                result.Add(new CaptureWindowEntry(hWnd, text, GetProcessName(pid)));
                return true;
            }, IntPtr.Zero);

            return result.OrderBy(w => w.Title, StringComparer.CurrentCulture).ToList();
        }

        private static string GetProcessName(uint pid)
        {
            try
            {
                using Process process = Process.GetProcessById((int)pid);
                return process.ProcessName + ".exe";
            }
            catch
            {
                // 进程可能在枚举与查询之间退出
                return "unknown";
            }
        }
    }
}
