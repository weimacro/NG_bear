using System;

namespace NG_bear.core.MultiInstance
{
    /// <summary>
    /// 游戏输入的统一出口。
    ///
    /// 两种输入在能力与风险上完全不同，调用方必须明确自己要哪一种：
    ///   - 前台物理级：SendInput，等价于玩家真的按键，只能作用于当前前台窗口；
    ///   - 后台消息级：PostMessage 到指定 hwnd，不改变焦点。
    ///
    /// 后台路径要求游戏处于可选 Hook 插件的启用状态：游戏失活时会暂停自己的更新循环，
    /// 只发消息角色不会持续移动（见 core/Plugins）。
    /// </summary>
    public interface IGameInputService
    {
        /// <summary>
        /// 前台物理按键。hwnd 不是当前前台窗口时直接拒绝（避免把按键打进别的程序）。
        /// </summary>
        void SendForegroundKey(IntPtr hwnd, uint vk);

        /// <summary>
        /// 前台逐字符文本。hwnd 不是当前前台窗口时直接拒绝。
        /// </summary>
        void SendForegroundText(IntPtr hwnd, string text);

        /// <summary>
        /// 后台单击：投递一对带 scancode 的 WM_KEYDOWN / WM_KEYUP，不改变焦点。
        /// </summary>
        void SendBackgroundKey(IntPtr hwnd, uint vk);

        /// <summary>
        /// 后台按住一个键：WM_KEYDOWN 后等待 holdMs，再发 WM_KEYUP。
        /// 移动类操作必须持续按键，单击式的按下/抬起通常不会产生位移。
        /// 按住期间会同步阻塞，调用方应放到后台线程执行。
        /// </summary>
        void SendBackgroundKeyHold(IntPtr hwnd, uint vk, int holdMs);

        /// <summary>
        /// 后台连按同一个键 count 次（清空输入框用的退格）。
        /// </summary>
        void SendBackgroundKeyRepeat(IntPtr hwnd, uint vk, int count);

        /// <summary>
        /// 后台逐字符输入。asKeyEvents=true 时按 VK + Shift 发 WM_KEYDOWN/UP
        /// （游戏自绘输入框通常只认按键消息）；false 时发 WM_CHAR
        /// （标准 Win32 输入框的通用路径，可作为校验失败后的备用策略）。
        /// </summary>
        void SendBackgroundText(IntPtr hwnd, string text, int charDelayMs = 30, bool asKeyEvents = true);

        /// <summary>
        /// 后台单击客户区坐标（像素）：WM_MOUSEMOVE → WM_LBUTTONDOWN → WM_LBUTTONUP。
        /// 不移动系统光标、不改变焦点，坐标按客户区计。
        /// </summary>
        void SendBackgroundClick(IntPtr hwnd, int clientX, int clientY);
    }
}
