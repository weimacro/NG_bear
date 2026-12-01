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
        /// 游戏主窗口的类名。官方启动器（NetcraftLauncher / updater.exe）现在是独立进程，
        /// 旧版本的启动器界面则与游戏同进程（CEF）。只有认游戏主窗口类名，
        /// 才不会把启动器、更新器或 CEF 弹窗当成游戏窗口。
        /// </summary>
        public const string MainWindowClass = "CIrrDeviceWin32";
    }
}
