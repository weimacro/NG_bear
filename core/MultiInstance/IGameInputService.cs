using System;

namespace NG_bear.core.MultiInstance
{
    /// <summary>
    /// 游戏输入的统一出口。
    ///
    /// 两种输入在能力与风险上完全不同，调用方必须明确自己要哪一种：
    ///   - 前台物理级：SendInput，等价于玩家真的按键，只能作用于当前前台窗口；
    ///   - 后台消息级：PostMessage 到指定 hwnd，不改变焦点，但游戏是否接受尚未验证。
    ///
    /// 当前阶段只有前台路径被账号切换使用；后台路径是给未来的自动任务预留的入口，
    /// 不要在自动任务之外调用它。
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
        /// 后台按键（投递 WM_KEYDOWN / WM_KEYUP 到指定窗口，不改变焦点）。
        /// 目前只作为接口预留：游戏是否处理这类消息需要实机验证。
        /// </summary>
        void SendBackgroundKey(IntPtr hwnd, uint vk);

        /// <summary>
        /// 后台文本（逐字符投递 WM_CHAR）。同样需要实机验证游戏是否接受。
        /// </summary>
        void SendBackgroundText(IntPtr hwnd, string text);
    }
}
