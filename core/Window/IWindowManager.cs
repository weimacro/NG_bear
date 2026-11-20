using System;
using System.Drawing;

namespace NG_bear.core.Window
{
    public interface IWindowManager
    {
        // 按进程名查找游戏窗口，返回窗口句柄（找不到返回 IntPtr.Zero）
        IntPtr FindWindow(string processName);

        // 枚举当前所有「游戏主窗口」（进程名 + 主窗口类名 + 可见），用于多开。
        // 返回的句柄顺序不保证，调用方自行排序 / 建字典。
        System.Collections.Generic.IReadOnlyList<IntPtr> GetAllGameWindows();

        // 判断指定窗口是否在前台
        bool IsForeground(IntPtr hwnd);

        // 把指定窗口切到前台（输入前必须调用）
        bool Activate(IntPtr hwnd);

        // 获取窗口在屏幕上的矩形（含标题栏和边框）
        Rectangle GetWindowRect(IntPtr hwnd);

        // 获取客户区在屏幕上的矩形（不含标题栏和边框）
        Rectangle GetClientScreenRect(IntPtr hwnd);

        // 设置 HUD 的扩展样式：从 Alt+Tab 隐藏（WS_EX_TOOLWINDOW，永久保留）
        void SetHudStyles(IntPtr hwnd);

        // 动态开关 WS_EX_NOACTIVATE：
        //   true  —— 永不激活，HUD 不抢游戏键盘焦点（纯列表模式用）
        //   false —— 允许激活，HUD 里的输入框才能拿到键盘焦点（编辑模式用）
        void SetNoActivate(IntPtr hwnd, bool enabled);

        // 动态开关 WS_EX_TRANSPARENT（整窗鼠标穿透）：
        //   true  —— 点击全部落到下面的游戏窗口（纯展示模式）
        //   false —— HUD 自己接收鼠标（布局编辑 / 账号编辑 / 标点面板交互）
        // 只有整窗级的穿透能跨进程生效；WM_NCHITTEST 返回 HTTRANSPARENT 只在同线程有效
        void SetClickThrough(IntPtr hwnd, bool enabled);

        // 强制改变窗口尺寸（HUD 在 SetParent 成子窗口后，WPF 的 Width/Height 不总生效）
        void ResizeWindow(IntPtr hwnd, int width, int height);

        // 强制改变窗口位置（挂成子窗口后坐标相对父窗口客户区，SetParent 的默认位置不适用）
        void MoveWindow(IntPtr hwnd, int x, int y);

        // 强制把键盘焦点设置到指定窗口（跨进程也能用）
        void ForceFocusToWindow(IntPtr hwnd);

        // 监听窗口的位置/大小变化，以及前台窗口切换。
        //   onMoved             —— 位置/大小变化（拖动游戏窗口时每个像素都会触发，必须够轻）
        //   onForegroundChanged —— 前台窗口切换（切走 / 切回游戏，用来重新判定 HUD 显隐）
        // 两者传 null 时都退回到 onMoved。
        // WinEventHook 是 OUTOFCONTEXT 模式，回调跟着「安装钩子的线程」走，
        // 所以必须在 UI 线程调用本方法，否则回调永远收不到。
        void StartWindowTracking(IntPtr hwnd, Action onMoved, Action? onForegroundChanged = null);

        /// <summary>
        /// 被跟踪的游戏窗口开始被拖动 / 缩放（EVENT_SYSTEM_MOVESIZESTART）。
        /// HUD 在这段时间里直接隐身，松手再瞬间出现，避免跟随时序抖动。
        /// </summary>
        event Action? GameWindowMoveStarted;

        /// <summary>被跟踪的游戏窗口结束拖动 / 缩放（EVENT_SYSTEM_MOVESIZEEND）</summary>
        event Action? GameWindowMoveEnded;

        // 停止监听（重复调用无害）
        void StopWindowTracking();

        // 窗口是否已最小化
        bool IsWindowMinimized(IntPtr hwnd);

        // 登记「前台豁免」窗口：顶层 HUD 被点击时自己会变成前台窗口，
        // 状态机要能把这些窗口排除掉，才不会误判「游戏不在前台」而隐藏正在编辑的 HUD
        void RegisterForegroundExempt(IntPtr hwnd);

        // 注销「前台豁免」
        void UnregisterForegroundExempt(IntPtr hwnd);

        // 当前前台窗口是不是已登记的「前台豁免」窗口。
        // 注意：系统没有前台窗口（切换过程中的瞬时状态）时也返回 true，
        // 避免 HUD 因为这一帧被误判成「用户切走了」
        bool IsForegroundExempt();
    }
}