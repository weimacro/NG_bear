using System;
using System.Runtime.InteropServices;
using System.Threading;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.core.Input
{
    public class InputSimulator : IInputSimulator
    {
        // ===== 接口实现 =====
        public void MoveMouseTo(int screenX, int screenY)
        {
            // 用 SendInput 的绝对移动而不是 SetCursorPos：
            // SendInput 产生的事件带 INJECTED 标记，切号期间的鼠标锁会放行；
            // SetCursorPos 会被当成用户的真实移动吞掉。
            int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (width <= 1 || height <= 1)
                return;

            int nx = (int)Math.Round((screenX - left) * 65535.0 / (width - 1));
            int ny = (int)Math.Round((screenY - top) * 65535.0 / (height - 1));
            nx = Math.Clamp(nx, 0, 65535);
            ny = Math.Clamp(ny, 0, 65535);

            var input = MouseInput(nx, ny,
                MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
            Thread.Sleep(50);
        }

        public void LeftClick()
        {
            SendMouse(MOUSEEVENTF_LEFTDOWN);
            Thread.Sleep(20);
            SendMouse(MOUSEEVENTF_LEFTUP);
            Thread.Sleep(50);
        }

        public void LeftDoubleClick()
        {
            LeftClick();
            Thread.Sleep(50);
            LeftClick();
        }

        public void TypeText(string text, int keyDelayMs = 40)
        {
            if (string.IsNullOrEmpty(text))
                return;

            // 必须逐字符发送并留出处理时间：游戏自绘输入框按帧收键，
            // 一次 SendInput 灌入整串（或间隔太短）会丢字
            int delay = Math.Max(10, keyDelayMs);
            foreach (char c in text)
            {
                SendInput(1, new[] { CharInput(c) }, Marshal.SizeOf(typeof(INPUT)));
                Thread.Sleep(delay);
            }
        }

        public void PressKey(uint virtualKeyCode)
        {
            SendKey(virtualKeyCode, false);
            Thread.Sleep(20);
            SendKey(virtualKeyCode, true);
            Thread.Sleep(50);
        }

        public void PressKeyRepeat(uint virtualKeyCode, int count)
        {
            if (count <= 0)
                return;

            // 按下/释放成对放进同一个数组，一次 SendInput 全部发出去
            var inputs = new INPUT[count * 2];
            for (int i = 0; i < count; i++)
            {
                inputs[i * 2] = KeyInput(virtualKeyCode, false);
                inputs[i * 2 + 1] = KeyInput(virtualKeyCode, true);
            }

            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            Thread.Sleep(50 + Math.Min(count * 3, 150));
        }

        // ===== 构造 INPUT 的小工具 =====
        private static void SendMouse(uint flags)
        {
            var input = MouseInput(0, 0, flags);
            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void SendKey(uint virtualKeyCode, bool up)
        {
            var input = KeyInput(virtualKeyCode, up);
            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
        }

        private static INPUT MouseInput(int dx, int dy, uint flags)
        {
            return new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dx = dx,
                        dy = dy,
                        mouseData = 0,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };
        }

        private static INPUT KeyInput(uint virtualKeyCode, bool up)
        {
            return new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = (ushort)virtualKeyCode,
                        wScan = 0,
                        dwFlags = up ? KEYEVENTF_KEYUP : 0,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };
        }

        private static INPUT CharInput(char c)
        {
            return new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = c,
                        dwFlags = KEYEVENTF_UNICODE,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };
        }
    }
}
