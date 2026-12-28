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
        public const int Enter = 0x0D;
        public const int Space = 0x20;
        public const int D = 0x44;
        public const int F6 = 0x75;
        public const int F9 = 0x78;
        public const int F12 = 0x7B;
        public const int V = 0x56;
        public const int LWin = 0x5B;
        public const int RWin = 0x5C;

        /// <summary>
        /// 把脚本 / 配置里的按键名转成虚拟键码：支持单字母、单数字和常用命名键。
        /// 认不出来的返回空格，避免把 0 当成有效键发出去。
        /// </summary>
        public static uint Resolve(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return Space;

            string key = name.Trim().ToUpperInvariant();
            return key switch
            {
                "SPACE" => Space,
                "ESC" or "ESCAPE" => Escape,
                "ENTER" or "RETURN" => Enter,
                "TAB" => Tab,
                "SHIFT" => Shift,
                "CTRL" or "CONTROL" => Control,
                "ALT" => Menu,
                _ => ResolveNamedOrSingle(key),
            };
        }

        private static uint ResolveNamedOrSingle(string key)
        {
            switch (key)
            {
                case "BACKSPACE": return 0x08;
                case "DELETE" or "DEL": return 0x2E;
                case "INSERT" or "INS": return 0x2D;
                case "HOME": return 0x24;
                case "END": return 0x23;
                case "PAGEUP" or "PGUP": return 0x21;
                case "PAGEDOWN" or "PGDN": return 0x22;
                case "LEFT": return 0x25;
                case "UP": return 0x26;
                case "RIGHT": return 0x27;
                case "DOWN": return 0x28;
            }

            // F1 ~ F12
            if (key.Length is 2 or 3 && key[0] == 'F'
                && int.TryParse(key[1..], out int number) && number >= 1 && number <= 12)
                return (uint)(0x6F + number);

            return key.Length == 1 ? (uint)key[0] : (uint)Space;
        }
    }
}
