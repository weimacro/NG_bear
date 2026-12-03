using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Input;

namespace NG_bear.core.Platform
{
    /// <summary>可在「快捷键」页修改的全局热键。</summary>
    public enum HotkeyAction
    {
        /// <summary>唤出 / 收起主控台。</summary>
        Console,
        /// <summary>唤出 / 收起 HUD 控制台。</summary>
        HudConsole,
        /// <summary>唤出 / 收起标点 HUD。</summary>
        WaypointHud,
        /// <summary>打开样式目录（开发用）。</summary>
        Catalog,
        /// <summary>停止当前任务。</summary>
        StopTask,
    }

    /// <summary>
    /// 全局热键配置：默认按键、用户修改、持久化与变更通知。
    /// 各窗口注册热键时读取这里的组合键，并在 Changed 后重新注册。
    /// 配置文件：%AppData%\NG_bear\hotkeys.json。
    /// </summary>
    public static class HotkeySettings
    {
        private static readonly object Gate = new();
        private static readonly Dictionary<HotkeyAction, int[]> Values = new();
        private static bool _loaded;

        private static readonly Dictionary<HotkeyAction, int[]> Defaults = new()
        {
            [HotkeyAction.Console] = new[] { VirtualKeys.F9 },
            [HotkeyAction.HudConsole] = new[] { VirtualKeys.F6 },
            [HotkeyAction.WaypointHud] = new[] { VirtualKeys.Menu, VirtualKeys.V },
            [HotkeyAction.Catalog] = new[] { VirtualKeys.Control, VirtualKeys.Shift, VirtualKeys.D },
            [HotkeyAction.StopTask] = new[] { VirtualKeys.F12 },
        };

        /// <summary>任意热键被修改后触发；监听者据此重新注册。</summary>
        public static event Action? Changed;

        private static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NG_bear",
            "hotkeys.json");

        /// <summary>取某个功能的当前热键；返回副本，调用方不能直接改内部数组。</summary>
        public static int[] Get(HotkeyAction action)
        {
            EnsureLoaded();
            return (int[])Values[action].Clone();
        }

        /// <summary>恢复某个功能的默认热键。</summary>
        public static int[] GetDefault(HotkeyAction action) => (int[])Defaults[action].Clone();

        /// <summary>写回新的热键组合并通知各窗口重新注册。</summary>
        public static void Set(HotkeyAction action, IReadOnlyList<int> keys)
        {
            if (keys == null || keys.Count == 0) return;

            EnsureLoaded();

            int[] normalized = keys.Distinct().Take(4).ToArray();
            if (normalized.Length == 0) return;
            if (Values[action].SequenceEqual(normalized)) return;

            Values[action] = normalized;
            Save();
            Changed?.Invoke();
        }

        /// <summary>把热键显示成 "Ctrl+Shift+D" 这样的文本。</summary>
        public static string Describe(HotkeyAction action) => DescribeKeys(Get(action));

        public static string DescribeKeys(IEnumerable<int> keys)
            => string.Join("+", keys.Select(KeyName));

        private static string KeyName(int vk)
        {
            switch (vk)
            {
                case VirtualKeys.Control: return "Ctrl";
                case VirtualKeys.Shift: return "Shift";
                case VirtualKeys.Menu: return "Alt";
                case VirtualKeys.LWin:
                case VirtualKeys.RWin: return "Win";
            }

            Key key = KeyInterop.KeyFromVirtualKey(vk);
            return key == Key.None ? $"0x{vk:X2}" : key.ToString();
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;

            lock (Gate)
            {
                if (_loaded) return;

                foreach ((HotkeyAction action, int[] keys) in Defaults)
                    Values[action] = (int[])keys.Clone();

                try
                {
                    if (File.Exists(SettingsPath))
                    {
                        var saved = JsonSerializer.Deserialize<Dictionary<string, int[]>>(
                            File.ReadAllText(SettingsPath));

                        if (saved != null)
                        {
                            foreach ((HotkeyAction action, int[] fallback) in Defaults)
                            {
                                if (saved.TryGetValue(action.ToString(), out int[]? keys)
                                    && keys is { Length: > 0 })
                                {
                                    Values[action] = keys.Distinct().Take(4).ToArray();
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // 配置损坏时保持默认热键，不影响程序启动
                }

                _loaded = true;
            }
        }

        private static void Save()
        {
            try
            {
                string? dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var data = Values.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value);
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(data));
            }
            catch
            {
                // 保存失败只影响下次启动，不打断当前操作
            }
        }
    }
}
