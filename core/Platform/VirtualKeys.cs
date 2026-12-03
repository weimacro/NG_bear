namespace NG_bear.core.Platform
{
    /// <summary>
    /// 键盘虚拟键码常量：热键注册、按键模拟、键盘钩子共用一份，避免各处再写魔法数字。
    /// 只收录项目实际用到的键；需要新键时加到这里。
    /// </summary>
    public static class VirtualKeys
    {
        public const int Shift = 0x10;
        public const int Control = 0x11;
        public const int Menu = 0x12;      // Alt
        public const int Escape = 0x1B;
        public const int Tab = 0x09;
        public const int D = 0x44;
        public const int F6 = 0x75;
        public const int F9 = 0x78;
        public const int F12 = 0x7B;
        public const int V = 0x56;
        public const int LWin = 0x5B;
        public const int RWin = 0x5C;
    }
}
