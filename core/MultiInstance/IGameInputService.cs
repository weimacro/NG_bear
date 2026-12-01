using System;

namespace NG_bear.core.MultiInstance
{
    /// <summary>后台鼠标键。</summary>
    public enum BackgroundMouseButton
    {
        Left,
        Right,
    }

    /// <summary>
    /// 游戏输入的统一出口。
    ///
    /// 全部输入走后台消息级：PostMessage 到指定 hwnd，不抢焦点、不移动真实光标。
    ///
    /// 后台路径要求游戏处于可选 Hook 插件的启用状态：游戏失活时会暂停自己的更新循环，
    /// 只发消息角色不会持续移动（见 core/Plugins）。
    /// </summary>
    public interface IGameInputService
    {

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

        /// <summary>
        /// 后台按下鼠标键并保持，直到调用 <see cref="SendBackgroundMouseUp"/>。
        /// 长按类操作（钓鱼抛竿 / 收杆）用；不阻塞、不移动系统光标。
        /// </summary>
        void SendBackgroundMouseDown(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY);

        /// <summary>后台释放之前按下的鼠标键。</summary>
        void SendBackgroundMouseUp(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY);

        /// <summary>
        /// 按住期间补发鼠标移动（wParam 带按键位），让游戏持续认为该键处于按下状态。
        /// 不改按下/抬起状态，也不移动系统光标。
        /// </summary>
        void SendBackgroundMouseMove(IntPtr hwnd, BackgroundMouseButton button, int clientX, int clientY);

        /// <summary>
        /// 系统级鼠标按下（SendInput，不改光标位置、不抢焦点）。
        /// 游戏世界内必须读真实按键状态的长按只能用这种方式；仅当 hwnd 在前台时发送。
        /// 返回 false 表示未发送或发送失败（非前台 / 权限不足）。
        /// </summary>
        bool SendSystemMouseDown(IntPtr hwnd, BackgroundMouseButton button);

        /// <summary>系统级鼠标抬起：无条件发送，确保不会把按键卡在按下状态。</summary>
        void SendSystemMouseUp(IntPtr hwnd, BackgroundMouseButton button);
    }
}
