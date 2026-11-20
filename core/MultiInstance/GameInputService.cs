using NG_bear.core.Direction;
using NG_bear.core.Input;
using NG_bear.core.Logging;
using NG_bear.core.Window;
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace NG_bear.core.MultiInstance
{
    /// <summary>
    /// IGameInputService 的实现。
    ///
    /// 前台：复用现有的 IInputSimulator（SendInput），只允许打到当前前台窗口；
    /// 后台：PostMessage 消息级输入，不抢焦点、不改激活状态。
    /// 后台按键要真正驱动角色，游戏必须由可选 Hook 插件保持更新循环。
    /// </summary>
    public sealed class GameInputService : IGameInputService
    {
        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const uint WM_CHAR = 0x0102;
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;

        // 鼠标消息的 wParam：左键按下时带上 MK_LBUTTON，游戏据此判断拖拽/点击
        private const int MK_LBUTTON = 0x0001;

        // MapVirtualKey 的转换类型：虚拟键码 → scancode
        private const uint MAPVK_VK_TO_VSC = 0;

        private const uint VK_SHIFT = 0x10;
        private const uint VK_RETURN = 0x0D;
        private const uint SHIFT_SCANCODE = 0x2A;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern short VkKeyScanW(char ch);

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
            // 单击也留一点保持时间，避免游戏在同一帧收到 down/up 后直接忽略
            SendBackgroundKeyHold(hwnd, vk, 50);
        }

        public void SendBackgroundKeyHold(IntPtr hwnd, uint vk, int holdMs)
        {
            if (hwnd == IntPtr.Zero) return;

            bool foreground = _windowManager.IsForeground(hwnd);
            uint scan = MapVirtualKey(vk, MAPVK_VK_TO_VSC);

            // lParam 要带 scancode：奶块按 scancode 组装输入，缺失时按键会被忽略
            int keyDownLParam = 1 | ((int)scan << 16);
            int keyUpLParam = unchecked((int)0xC0000000) | keyDownLParam;

            // 消息必须成对：先 DOWN 再 UP，否则游戏会认为键一直按着
            PostMessage(hwnd, WM_KEYDOWN, new IntPtr(vk), new IntPtr(keyDownLParam));
            if (holdMs > 0) Thread.Sleep(holdMs);
            PostMessage(hwnd, WM_KEYUP, new IntPtr(vk), new IntPtr(keyUpLParam));

            DirectionLog.Detail(_logService, "input_bg_key",
                ("hwnd", hwnd), ("vk", vk), ("scan", scan),
                ("hold_ms", holdMs), ("fg", foreground));
        }

        public void SendBackgroundKeyRepeat(IntPtr hwnd, uint vk, int count)
        {
            for (int i = 0; i < count; i++)
                SendBackgroundKeyHold(hwnd, vk, 15);
        }

        public void SendBackgroundText(IntPtr hwnd, string text, int charDelayMs = 30, bool asKeyEvents = true)
        {
            if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(text))
                return;

            int delay = Math.Max(5, charDelayMs);
            foreach (char c in text)
            {
                if (asKeyEvents)
                    SendCharAsKey(hwnd, c);
                else
                    PostMessage(hwnd, WM_CHAR, new IntPtr(c), new IntPtr(1));

                Thread.Sleep(delay);
            }

            DirectionLog.Detail(_logService, "input_bg_text",
                ("hwnd", hwnd), ("chars", text.Length), ("delay_ms", delay),
                ("key_events", asKeyEvents), ("fg", _windowManager.IsForeground(hwnd)));
        }

        /// <summary>
        /// 把一个字符拆成「Shift(可选) + 按键 + 抬起」。
        /// 奶块的输入框只处理 WM_KEYDOWN，单发 WM_CHAR 会被丢弃；
        /// VkKeyScan 映射不到的字符（中文等）退回 WM_CHAR。
        /// </summary>
        private static void SendCharAsKey(IntPtr hwnd, char c)
        {
            if (c == '\r' || c == '\n')
            {
                PostKey(hwnd, VK_RETURN, MapVirtualKey(VK_RETURN, MAPVK_VK_TO_VSC), false);
                PostKey(hwnd, VK_RETURN, MapVirtualKey(VK_RETURN, MAPVK_VK_TO_VSC), true);
                return;
            }

            short scan = VkKeyScanW(c);
            if (scan == -1)
            {
                PostMessage(hwnd, WM_CHAR, new IntPtr(c), new IntPtr(1));
                return;
            }

            uint vk = (uint)(scan & 0xFF);
            bool needShift = (scan & 0x0100) != 0;
            uint scancode = MapVirtualKey(vk, MAPVK_VK_TO_VSC);

            if (needShift)
                PostKey(hwnd, VK_SHIFT, SHIFT_SCANCODE, false);

            PostKey(hwnd, vk, scancode, false);
            PostKey(hwnd, vk, scancode, true);

            if (needShift)
                PostKey(hwnd, VK_SHIFT, SHIFT_SCANCODE, true);
        }

        private static void PostKey(IntPtr hwnd, uint vk, uint scancode, bool keyUp)
        {
            uint lParam = 1u | (scancode << 16);
            if (keyUp)
                lParam |= 0xC0000000u;   // 抬起：前一次状态 + 转换位

            PostMessage(hwnd,
                keyUp ? WM_KEYUP : WM_KEYDOWN,
                new IntPtr((int)vk),
                new IntPtr((int)lParam));
        }

        public void SendBackgroundClick(IntPtr hwnd, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero)
                return;

            // lParam 低 16 位是 x、高 16 位是 y（客户区像素）
            int lParam = (clientY << 16) | (clientX & 0xFFFF);

            // 先放一条 MOUSEMOVE：多数自绘 UI 依赖 hover 才把控件设为可点击
            PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, new IntPtr(lParam));
            Thread.Sleep(20);
            PostMessage(hwnd, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), new IntPtr(lParam));
            Thread.Sleep(40);
            PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, new IntPtr(lParam));

            DirectionLog.Detail(_logService, "input_bg_click",
                ("hwnd", hwnd), ("x", clientX), ("y", clientY),
                ("fg", _windowManager.IsForeground(hwnd)));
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
