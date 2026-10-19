using System;
using System.Drawing;

namespace NG_bear.core.Window
{
    public interface IWindowManager
    {
        // 按进程名查找游戏窗口，返回窗口句柄（找不到返回 IntPtr.Zero）
        IntPtr FindWindow(string processName);

        // 判断指定窗口是否在前台
        bool IsForeground(IntPtr hwnd);

        // 把指定窗口切到前台（输入前必须调用）
        bool Activate(IntPtr hwnd);

        // 获取窗口在屏幕上的矩形（含标题栏和边框）
        Rectangle GetWindowRect(IntPtr hwnd);

        // 获取客户区在屏幕上的矩形（不含标题栏和边框）
        Rectangle GetClientScreenRect(IntPtr hwnd);

        // 把客户区内的坐标转换成屏幕坐标
        Point ClientToScreen(IntPtr hwnd, Point clientPoint);

        // 把 childHwnd 变成 parentHwnd 的子窗口（HUD 跟随游戏窗口移动/最小化）
        bool SetParent(IntPtr childHwnd, IntPtr parentHwnd);

        // 从 Alt+Tab 列表里去掉（ShowInTaskbar=False 做不到这一点）
        void HideFromAltTab(IntPtr hwnd);

        // 设置 HUD 的扩展样式：从 Alt+Tab 隐藏（WS_EX_TOOLWINDOW，永久保留）
        void SetHudStyles(IntPtr hwnd);

        // 动态开关 WS_EX_NOACTIVATE：
        //   true  —— 永不激活，HUD 不抢游戏键盘焦点（纯列表模式用）
        //   false —— 允许激活，HUD 里的输入框才能拿到键盘焦点（编辑模式用）
        void SetNoActivate(IntPtr hwnd, bool enabled);

        // 强制改变窗口尺寸（HUD 在 SetParent 成子窗口后，WPF 的 Width/Height 不总生效）
        void ResizeWindow(IntPtr hwnd, int width, int height);

        // 强制改变窗口位置（挂成子窗口后坐标相对父窗口客户区，SetParent 的默认位置不适用）
        void MoveWindow(IntPtr hwnd, int x, int y);

        // 强制把键盘焦点设置到指定窗口（跨进程也能用）
        void ForceFocusToWindow(IntPtr hwnd);

        // 监听窗口的位置/大小变化，以及前台窗口切换；发生变化时回调 onMoved。
        // WinEventHook 是 OUTOFCONTEXT 模式，回调跟着「安装钩子的线程」走，
        // 所以必须在 UI 线程调用本方法，否则回调永远收不到。
        void StartWindowTracking(IntPtr hwnd, Action onMoved);

        // 停止监听（重复调用无害）
        void StopWindowTracking();

        // 窗口是否已最小化
        bool IsWindowMinimized(IntPtr hwnd);

        // 鼠标穿透：HUD 上的点击直接落到下面的窗口（游戏）上
        void SetClickThrough(IntPtr hwnd, bool enabled);

        // 登记「前台豁免」窗口：顶层 HUD 被点击时自己会变成前台窗口，
        // 状态机要能把这些窗口排除掉，才不会误判「游戏不在前台」而隐藏正在编辑的 HUD
        void RegisterForegroundExempt(IntPtr hwnd);

        // 注销「前台豁免」
        void UnregisterForegroundExempt(IntPtr hwnd);

        // 当前前台窗口是不是已登记的「前台豁免」窗口
        bool IsForegroundExempt();
    }
}