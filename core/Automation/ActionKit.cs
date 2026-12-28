using NG_bear.core.Logging;
using NG_bear.core.MultiInstance;
using System;
using System.Threading;

namespace NG_bear.core.Automation
{
    /// <summary>
    /// 原子动作：后台消息输入的唯一入口，负责「动作 + 稳定等待」。
    ///
    /// 以后做任务脚本 / 材料循环时只允许调用这里，不允许业务代码直接碰 IGameInputService、
    /// 也不允许散落 Thread.Sleep：等待时长集中在一处，以后要整体调慢/调快只改这里。
    /// </summary>
    public sealed class ActionKit
    {
        /// <summary>游戏输入框的退格键（清空旧内容用）。</summary>
        public const uint BackspaceKey = 0x08;

        private readonly IGameInputService _input;
        private readonly ILogService _logService;

        public ActionKit(IGameInputService input, ILogService logService)
        {
            _input = input;
            _logService = logService;
        }

        /// <summary>后台单击客户区坐标（不移动系统光标、不改变焦点），随后等界面稳定。</summary>
        public void Click(IntPtr hwnd, int clientX, int clientY, int settleMs = 120)
        {
            if (hwnd == IntPtr.Zero) return;

            _input.SendBackgroundClick(hwnd, clientX, clientY);
            Sleep(settleMs);
        }

        /// <summary>连续退格清空输入框。</summary>
        public void ClearText(IntPtr hwnd, int count = 20, int settleMs = 120)
        {
            if (hwnd == IntPtr.Zero) return;

            _input.SendBackgroundKeyRepeat(hwnd, BackspaceKey, count);
            Sleep(settleMs);
        }

        /// <summary>后台连按同一个键 count 次（脚本「连按」块用）。</summary>
        public void RepeatKey(IntPtr hwnd, uint virtualKey, int count, int settleMs = 120)
        {
            if (hwnd == IntPtr.Zero || count <= 0) return;

            _input.SendBackgroundKeyRepeat(hwnd, virtualKey, count);
            Sleep(settleMs);
        }

        /// <summary>
        /// 逐字符输入。
        /// asKeyEvents=true 走 VK + Shift 按键消息（游戏自绘输入框认这个）；
        /// false 走 WM_CHAR（标准 Win32 输入框的通用路径，作为校验失败后的备用策略）。
        /// </summary>
        public void TypeText(IntPtr hwnd, string text, int charDelayMs = 45,
            bool asKeyEvents = true, int settleMs = 150)
        {
            if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(text)) return;

            _input.SendBackgroundText(hwnd, text, charDelayMs, asKeyEvents);
            Sleep(settleMs);
        }

        /// <summary>按住一个键（移动类操作必须持续按键）。</summary>
        public void HoldKey(IntPtr hwnd, uint virtualKey, int holdMs, int settleMs = 0)
        {
            if (hwnd == IntPtr.Zero) return;

            _input.SendBackgroundKeyHold(hwnd, virtualKey, holdMs);
            Sleep(settleMs);
        }

        /// <summary>
        /// 按下鼠标键并保持（长按类操作：抛竿 / 收杆）。
        /// 按住时长由调用方按视觉结果控制，这里不做任何等待。
        /// </summary>
        public void MouseDown(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero) return;
            _input.SendBackgroundMouseDown(hwnd, button, clientX, clientY);
        }

        /// <summary>释放之前按下的鼠标键。</summary>
        public void MouseUp(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero) return;
            _input.SendBackgroundMouseUp(hwnd, button, clientX, clientY);
        }

        /// <summary>按住期间的心跳：补发带按键位的鼠标移动，维持游戏的按下判定。</summary>
        public void MouseMoveHold(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero) return;
            _input.SendBackgroundMouseMove(hwnd, button, clientX, clientY);
        }

        /// <summary>系统级鼠标按下（真实按键状态，游戏世界内的长按必须用它）。</summary>
        public bool SystemMouseDown(IntPtr hwnd, BackgroundMouseButton button)
            => _input.SendSystemMouseDown(hwnd, button);

        /// <summary>系统级鼠标抬起，无条件释放。</summary>
        public void SystemMouseUp(IntPtr hwnd, BackgroundMouseButton button)
            => _input.SendSystemMouseUp(hwnd, button);

        private static void Sleep(int milliseconds)
        {
            if (milliseconds > 0) Thread.Sleep(milliseconds);
        }
    }
}
