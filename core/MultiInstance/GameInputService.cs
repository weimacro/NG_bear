using NG_bear.core.Direction;
using NG_bear.core.Input;
using NG_bear.core.Logging;
using NG_bear.core.Window;
using System;
using System.Runtime.InteropServices;

namespace NG_bear.core.MultiInstance
{
    /// <summary>
    /// IGameInputService 的实现。
    ///
    /// 前台：复用现有的 IInputSimulator（SendInput），只允许打到当前前台窗口；
    /// 后台：PostMessage 消息级输入，不抢焦点，但游戏是否响应需要实机验证
    /// （奶块实测完全忽略后台消息，账号切换因此仍走前台）。
    /// </summary>
    public sealed class GameInputService : IGameInputService
    {
        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const uint WM_CHAR = 0x0102;

        // WM_KEYUP 的 lParam 固定为 0xC0000001（repeat=1、scancode 不影响游戏自绘输入框）
        private const int KeyUpLParam = unchecked((int)0xC0000001);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private readonly IInputSimulator _input;
        private readonly IWindowManager _windowManager;
        private readonly ILogService _logService;

        public GameInputService(IInputSimulator input, IWindowManager windowManager, ILogService logService)
        {
            _input = input;
            _windowManager = windowManager;
            _logService = logService;
        }

        public void SendForegroundKey(IntPtr hwnd, uint vk)
        {
            if (!EnsureForeground(hwnd, "key")) return;
            _input.PressKey(vk);
        }

        public void SendForegroundText(IntPtr hwnd, string text)
        {
            if (!EnsureForeground(hwnd, "text")) return;
            _input.TypeText(text);
        }

        public void SendBackgroundKey(IntPtr hwnd, uint vk)
        {
            if (hwnd == IntPtr.Zero) return;

            // 按键消息的顺序必须成对：先 DOWN 再 UP，否则游戏会认为键一直按着
            PostMessage(hwnd, WM_KEYDOWN, new IntPtr(vk), new IntPtr(1));
            PostMessage(hwnd, WM_KEYUP, new IntPtr(vk), new IntPtr(KeyUpLParam));

            DirectionLog.Detail(_logService, "input_bg_key",
                ("hwnd", hwnd), ("vk", vk));
        }

        public void SendBackgroundText(IntPtr hwnd, string text)
        {
            if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(text)) return;

            foreach (char c in text)
                PostMessage(hwnd, WM_CHAR, new IntPtr(c), new IntPtr(1));

            DirectionLog.Detail(_logService, "input_bg_text",
                ("hwnd", hwnd), ("len", text.Length));
        }

        /// <summary>
        /// 前台输入前确认目标窗口确实是当前前台窗口：
        /// 否则 SendInput 会把按键打进用户正在操作的其它程序。
        /// </summary>
        private bool EnsureForeground(IntPtr hwnd, string kind)
        {
            if (hwnd != IntPtr.Zero && !_windowManager.IsForeground(hwnd))
            {
                DirectionLog.Detail(_logService, "input_fg_rejected",
                    ("hwnd", hwnd), ("kind", kind), ("reason", "not_foreground"));
                return false;
            }

            return true;
        }
    }
}
