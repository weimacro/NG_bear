using NG_bear.core.Logging;
using NG_bear.core.Window;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.core.MultiInstance
{
    /// <summary>
    /// IGameInputService 的实现。
    ///
    /// 全部输入走后台消息级（PostMessage），不抢焦点、不移动真实光标。
    /// 按键要真正驱动角色，游戏必须由可选 Hook 插件保持更新循环。
    /// </summary>
    public sealed class GameInputService : IGameInputService
    {
        // 鼠标消息的 wParam：按下时带上对应按键位，游戏据此判断拖拽/点击/长按
        private const int MK_LBUTTON = 0x0001;
        private const int MK_RBUTTON = 0x0002;

        // MapVirtualKey 的转换类型：虚拟键码 → scancode
        private const uint MAPVK_VK_TO_VSC = 0;

        private const uint VK_SHIFT = 0x10;
        private const uint VK_RETURN = 0x0D;
        private const uint SHIFT_SCANCODE = 0x2A;

        private readonly IWindowManager _windowManager;
        private readonly ILogService _logService;

        public GameInputService(IWindowManager windowManager, ILogService logService)
        {
            _windowManager = windowManager;
            _logService = logService;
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

            StructuredLog.Detail(_logService, "input_bg_key",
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

            StructuredLog.Detail(_logService, "input_bg_text",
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
                (uint)(keyUp ? WM_KEYUP : WM_KEYDOWN),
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

            StructuredLog.Detail(_logService, "input_bg_click",
                ("hwnd", hwnd), ("x", clientX), ("y", clientY),
                ("fg", _windowManager.IsForeground(hwnd)));
        }

        public void SendBackgroundMouseDown(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero)
                return;

            int lParam = (clientY << 16) | (clientX & 0xFFFF);
            bool right = button == BackgroundMouseButton.Right;
            uint downMessage = (uint)(right ? WM_RBUTTONDOWN : WM_LBUTTONDOWN);
            int flag = right ? MK_RBUTTON : MK_LBUTTON;

            // 按下前先发一条带按键位的 MOUSEMOVE：自绘界面依赖 hover 状态才接收按下
            PostMessage(hwnd, WM_MOUSEMOVE, new IntPtr(flag), new IntPtr(lParam));
            Thread.Sleep(15);
            PostMessage(hwnd, downMessage, new IntPtr(flag), new IntPtr(lParam));

            StructuredLog.Detail(_logService, "input_bg_mouse_down",
                ("hwnd", hwnd), ("button", button), ("x", clientX), ("y", clientY),
                ("fg", _windowManager.IsForeground(hwnd)));
        }

        public void SendBackgroundMouseUp(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero)
                return;

            int lParam = (clientY << 16) | (clientX & 0xFFFF);
            bool right = button == BackgroundMouseButton.Right;
            uint upMessage = (uint)(right ? WM_RBUTTONUP : WM_LBUTTONUP);

            PostMessage(hwnd, upMessage, IntPtr.Zero, new IntPtr(lParam));

            StructuredLog.Detail(_logService, "input_bg_mouse_up",
                ("hwnd", hwnd), ("button", button), ("x", clientX), ("y", clientY),
                ("fg", _windowManager.IsForeground(hwnd)));
        }

        public void SendBackgroundMouseMove(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero)
                return;

            // 长按心跳：不写 Detail 日志，否则每秒十几条会刷爆日志
            int lParam = (clientY << 16) | (clientX & 0xFFFF);
            int flag = button == BackgroundMouseButton.Right ? MK_RBUTTON : MK_LBUTTON;

            PostMessage(hwnd, WM_MOUSEMOVE, new IntPtr(flag), new IntPtr(lParam));
        }

        public bool SendSystemMouseDown(IntPtr hwnd, BackgroundMouseButton button)
        {
            if (hwnd == IntPtr.Zero) return false;

            // 安全门：非前台绝对不按，否则真实鼠标事件会落到别的窗口上
            if (!_windowManager.IsForeground(hwnd))
            {
                StructuredLog.Detail(_logService, "input_sys_mouse_skip",
                    ("hwnd", hwnd), ("reason", "not_foreground"));
                return false;
            }

            uint flag = button == BackgroundMouseButton.Right
                ? MOUSEEVENTF_RIGHTDOWN
                : MOUSEEVENTF_LEFTDOWN;

            bool ok = SendMouseInput(flag);

            if (!ok)
            {
                _logService.Warning("输入",
                    "系统鼠标按下失败：游戏可能以管理员运行，请用管理员身份启动辅助");
            }

            StructuredLog.Detail(_logService, "input_sys_mouse_down",
                ("hwnd", hwnd), ("button", button), ("ok", ok));

            return ok;
        }

        public void SendSystemMouseUp(IntPtr hwnd, BackgroundMouseButton button)
        {
            uint flag = button == BackgroundMouseButton.Right
                ? MOUSEEVENTF_RIGHTUP
                : MOUSEEVENTF_LEFTUP;

            // 抬起不判前台：游戏刚失去前台也要释放，否则系统右键会一直卡在按下状态
            bool ok = SendMouseInput(flag);

            StructuredLog.Detail(_logService, "input_sys_mouse_up",
                ("hwnd", hwnd), ("button", button), ("ok", ok));
        }

        private static bool SendMouseInput(uint flag)
        {
            var input = new INPUT
            {
                type = INPUT_MOUSE,
                u = new INPUTUNION
                {
                    mi = new MOUSEINPUT
                    {
                        dx = 0,
                        dy = 0,
                        mouseData = 0,
                        dwFlags = flag,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero,
                    },
                },
            };

            return SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) == 1;
        }
    }
}
