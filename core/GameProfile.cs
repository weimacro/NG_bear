namespace NG_bear.core
{
    /// <summary>
    /// 游戏相关的固定配置集中在这里：进程名、主窗口类名。
    /// 游戏更新导致进程名或窗口类名变化时，只改这一个文件。
    /// </summary>
    public static class GameProfile
    {
        /// <summary>游戏进程名（带不带 .exe 都可以）</summary>
        public const string ProcessName = "netcraft.exe";

        /// <summary>
        /// 游戏主窗口的类名。同一个进程里还有启动器的 CEF 界面（Chrome_WidgetWin_0），
        /// 只有认这个类名才不会把辅助绑到启动器上。
        /// </summary>
        public const string MainWindowClass = "CIrrDeviceWin32";
    }
}
