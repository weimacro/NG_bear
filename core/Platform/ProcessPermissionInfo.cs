using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.core.Platform
{
    /// <summary>
    /// 进程权限快照：只读取令牌里的「是否提升」和「完整性级别」，用于把权限事实
    /// 与热键轮询、键盘钩子、后台输入这些具体能力分开记录。
    ///
    /// 只读查询，不申请权限、不触发 UAC、不改变任何窗口或输入行为。
    /// </summary>
    internal static class ProcessPermissionInfo
    {
        public readonly record struct Snapshot(
            int ProcessId,
            string ProcessName,
            bool? Elevated,
            string IntegrityLevel,
            string? Error)
        {
            public string ElevationText => Elevated switch
            {
                true => "管理员(elevated)",
                false => "普通用户(not elevated)",
                null => "未知",
            };
        }

        public static Snapshot Current()
        {
            using Process process = Process.GetCurrentProcess();
            return Query(process.Id, process.ProcessName);
        }

        /// <summary>按进程名查所有正在运行的实例；没有实例返回空列表。</summary>
        public static IReadOnlyList<Snapshot> FindAllByName(string processName)
        {
            string name = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? processName[..^4]
                : processName;

            Process[] processes = Process.GetProcessesByName(name);
            var result = new List<Snapshot>(processes.Length);
            try
            {
                foreach (Process process in processes)
                {
                    string? processNameActual;
                    try { processNameActual = process.ProcessName; }
                    catch { processNameActual = name; }

                    result.Add(Query(process.Id, processNameActual));
                }
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }

            return result;
        }

        public static Snapshot Query(int processId, string? processName = null)
        {
            string name = processName ?? $"PID {processId}";

            // PROCESS_QUERY_LIMITED_INFORMATION 允许普通权限进程查询更高完整性进程；
            // 受保护进程（反作弊）仍可能拒绝，失败原因要原样记录
            IntPtr processHandle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (processHandle == IntPtr.Zero)
            {
                return new Snapshot(processId, name, null, "无法读取",
                    $"OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) 失败，Win32 错误码 {Marshal.GetLastWin32Error()}");
            }

            IntPtr tokenHandle = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(processHandle, TOKEN_QUERY, out tokenHandle))
                {
                    return new Snapshot(processId, name, null, "无法读取",
                        $"OpenProcessToken 失败，Win32 错误码 {Marshal.GetLastWin32Error()}");
                }

                bool? elevated = TryReadElevation(tokenHandle, out string? elevationError);
                string integrity = TryReadIntegrityLevel(tokenHandle, out string? integrityError);

                return new Snapshot(processId, name, elevated, integrity,
                    elevationError ?? integrityError);
            }
            finally
            {
                if (tokenHandle != IntPtr.Zero)
                    CloseHandle(tokenHandle);
                CloseHandle(processHandle);
            }
        }

        public static string Describe(Snapshot snapshot)
            => $"{snapshot.ProcessName}(PID {snapshot.ProcessId})，{snapshot.ElevationText}，完整性级别 {snapshot.IntegrityLevel}"
               + (snapshot.Error == null ? "" : $"；读取异常：{snapshot.Error}");

        private static bool? TryReadElevation(IntPtr tokenHandle, out string? error)
        {
            error = null;
            int size = sizeof(int);
            IntPtr buffer = Marshal.AllocHGlobal(size);

            try
            {
                if (!GetTokenInformation(tokenHandle, TokenElevation, buffer, size, out _))
                {
                    error = $"GetTokenInformation(TokenElevation) 失败，Win32 错误码 {Marshal.GetLastWin32Error()}";
                    return null;
                }

                return Marshal.ReadInt32(buffer) != 0;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static string TryReadIntegrityLevel(IntPtr tokenHandle, out string? error)
        {
            error = null;

            GetTokenInformation(tokenHandle, TokenIntegrityLevel, IntPtr.Zero, 0, out int size);
            if (size <= 0)
            {
                error = $"GetTokenInformation(TokenIntegrityLevel) 取长度失败，Win32 错误码 {Marshal.GetLastWin32Error()}";
                return "未知";
            }

            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(tokenHandle, TokenIntegrityLevel, buffer, size, out _))
                {
                    error = $"GetTokenInformation(TokenIntegrityLevel) 失败，Win32 错误码 {Marshal.GetLastWin32Error()}";
                    return "未知";
                }

                var label = Marshal.PtrToStructure<TOKEN_MANDATORY_LABEL>(buffer);
                if (label.Label.Sid == IntPtr.Zero)
                    return "未知";

                IntPtr countPtr = GetSidSubAuthorityCount(label.Label.Sid);
                if (countPtr == IntPtr.Zero)
                    return "未知";

                int count = Marshal.ReadByte(countPtr);
                if (count == 0)
                    return "未知";

                IntPtr ridPtr = GetSidSubAuthority(label.Label.Sid, count - 1);
                if (ridPtr == IntPtr.Zero)
                    return "未知";

                uint rid = (uint)Marshal.ReadInt32(ridPtr);
                return rid switch
                {
                    0x0000 => "Untrusted(0x0000)",
                    0x1000 => "Low(0x1000)",
                    0x2000 => "Medium(0x2000)",
                    0x2100 => "Medium Plus(0x2100)",
                    0x3000 => "High(0x3000)",
                    0x4000 => "System(0x4000)",
                    0x5000 => "Protected(0x5000)",
                    _ => $"0x{rid:X4}",
                };
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }
}
