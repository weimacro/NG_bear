using NG_bear.core.Logging;
using NG_bear.core.Window;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.core.Launch
{
    /// <summary>
    /// 启动页「自动关闭公告」：游戏启动后监听游戏日志里的公告响应 / 进入世界事件，
    /// 向游戏窗口发送 Esc 关闭登录/进游戏时的公告弹窗，同时关闭标题含公告的独立窗口。
    /// </summary>
    public sealed class GameAnnouncementCloser : IDisposable
    {
        private const uint VK_ESCAPE = 0x1B;
        private const uint WM_CLOSE = 0x0010;
        private const uint MAPVK_VK_TO_VSC = 0;

        private readonly ILogService _log;
        private readonly IWindowManager _windowManager;
        private readonly object _sync = new();
        private CancellationTokenSource? _cts;
        private Task? _task;

        public GameAnnouncementCloser(ILogService log, IWindowManager windowManager)
        {
            _log = log;
            _windowManager = windowManager;
        }

        public bool IsRunning
        {
            get
            {
                lock (_sync) return _cts != null;
            }
        }

        public void Start(IntPtr gameHwnd, string? gameExePath)
        {
            Stop();
            var cts = new CancellationTokenSource();
            lock (_sync) _cts = cts;
            _task = Task.Run(() => RunAsync(gameHwnd, gameExePath, cts.Token));
        }

        public void Stop()
        {
            CancellationTokenSource? cts;
            lock (_sync)
            {
                cts = _cts;
                _cts = null;
            }
            if (cts == null) return;
            try { cts.Cancel(); } catch { /* 忽略 */ }
            cts.Dispose();
        }

        public void Dispose() => Stop();

        private async Task RunAsync(IntPtr gameHwnd, string? gameExePath, CancellationToken token)
        {
            try
            {
                IntPtr hwnd = gameHwnd;
                uint pid = 0;
                if (hwnd != IntPtr.Zero) GetWindowThreadProcessId(hwnd, out pid);

                string? gameLogPath = ResolveGameLogPath(gameExePath);
                long logOffset = 0;
                if (gameLogPath != null)
                {
                    try { logOffset = new FileInfo(gameLogPath).Length; } catch { /* 忽略 */ }
                }

                bool noticeSeen = false;
                bool worldSeen = false;
                bool escapeSent = false;
                DateTime startedAt = DateTime.UtcNow;

                while (!token.IsCancellationRequested && (DateTime.UtcNow - startedAt).TotalSeconds < 120)
                {
                    if (hwnd == IntPtr.Zero)
                    {
                        hwnd = _windowManager.FindWindow(GameProfile.ProcessName);
                        if (hwnd != IntPtr.Zero) GetWindowThreadProcessId(hwnd, out pid);
                    }

                    CloseAnnouncementWindows(pid);

                    if (gameLogPath != null && File.Exists(gameLogPath))
                    {
                        try
                        {
                            using var fs = new FileStream(gameLogPath, FileMode.Open, FileAccess.Read,
                                FileShare.ReadWrite | FileShare.Delete);
                            if (fs.Length < logOffset) logOffset = 0;
                            if (fs.Length > logOffset)
                            {
                                long readFrom = Math.Max(logOffset, fs.Length - (64 * 1024));
                                fs.Seek(readFrom, SeekOrigin.Begin);
                                using var reader = new StreamReader(fs, Encoding.UTF8);
                                string chunk = reader.ReadToEnd();
                                logOffset = fs.Position;
                                if (chunk.Contains("Notice Response errorcode 0", StringComparison.Ordinal) ||
                                    chunk.Contains("Notice Info Size", StringComparison.Ordinal))
                                    noticeSeen = true;
                                if (chunk.Contains("Page :menu/loadding destroy window.", StringComparison.Ordinal))
                                    worldSeen = true;
                            }
                        }
                        catch
                        {
                            // 日志文件被游戏占用时下一轮重试
                        }
                    }

                    if (!escapeSent && hwnd != IntPtr.Zero && (noticeSeen || worldSeen))
                    {
                        // 等公告弹窗真正显示出来再按 Esc；只发一次，避免反复开关暂停菜单
                        await Task.Delay(1200, token).ConfigureAwait(false);
                        SendEscape(hwnd);
                        escapeSent = true;
                        _log.Info("启动", "自动关闭公告：已向游戏窗口发送 Esc（检测到公告/进入世界）");
                    }

                    await Task.Delay(400, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // 正常停止
            }
            catch (Exception ex)
            {
                _log.Warning("启动", $"自动关闭公告异常：{ex.Message}");
            }
        }

        private static string? ResolveGameLogPath(string? gameExePath)
        {
            string? dir = null;
            try
            {
                if (!string.IsNullOrEmpty(gameExePath))
                    dir = Path.GetDirectoryName(gameExePath);
            }
            catch
            {
                // 忽略
            }
            if (string.IsNullOrEmpty(dir)) return null;
            return Path.Combine(dir!, "logs", "myeasylog.log");
        }

        private void CloseAnnouncementWindows(uint pid)
        {
            if (pid == 0) return;
            EnumWindows((hwnd, _) =>
            {
                try
                {
                    if (!IsWindowVisible(hwnd)) return true;
                    GetWindowThreadProcessId(hwnd, out uint windowPid);
                    if (windowPid != pid) return true;

                    int len = GetWindowTextLengthW(hwnd);
                    if (len <= 0 || len > 256) return true;
                    var sb = new StringBuilder(len + 1);
                    GetWindowTextW(hwnd, sb, sb.Capacity);
                    string title = sb.ToString();
                    if (IsAnnouncementTitle(title))
                    {
                        PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                        _log.Info("启动", $"自动关闭公告窗口：{title}");
                    }
                }
                catch
                {
                    // 枚举过程中窗口可能销毁
                }
                return true;
            }, IntPtr.Zero);
        }

        private static bool IsAnnouncementTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            return title.Contains("公告", StringComparison.OrdinalIgnoreCase) ||
                   title.Contains("Notice", StringComparison.OrdinalIgnoreCase) ||
                   title.Contains("Announcement", StringComparison.OrdinalIgnoreCase);
        }

        private static void SendEscape(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            uint scan = MapVirtualKey(VK_ESCAPE, MAPVK_VK_TO_VSC);
            int down = 1 | ((int)scan << 16);
            int up = unchecked((int)0xC0000000) | down;
            PostMessage(hwnd, WM_KEYDOWN, new IntPtr(VK_ESCAPE), new IntPtr(down));
            PostMessage(hwnd, WM_KEYUP, new IntPtr(VK_ESCAPE), new IntPtr(up));
        }
    }
}
