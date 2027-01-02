using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace NG_bear.core.Inventory
{
    /// <summary>
    /// 物品名称与分类：贴图名 → 游戏内中文名（随程序发布的 item_names.json）、别名归一、
    /// 类别判定与 99/组备注。与原型 inventory_report / materials_chart 的规则保持一致。
    /// </summary>
    public sealed class InventoryCatalog
    {
        public const int StackSize = 99;
        public const string UnknownCategory = "未识别";
        public const string OtherCategory = "杂项/其他";

        private readonly Dictionary<string, string> _zhNames;
        private readonly Dictionary<string, string> _nameByZh = new(StringComparer.OrdinalIgnoreCase);

        public InventoryCatalog(string itemNamesJsonPath)
        {
            if (!File.Exists(itemNamesJsonPath))
                throw new FileNotFoundException($"物品中文名字典不存在：{itemNamesJsonPath}");

            _zhNames = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(itemNamesJsonPath))
                       ?? new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> pair in _zhNames)
            {
                if (!string.IsNullOrWhiteSpace(pair.Value) && !_nameByZh.ContainsKey(pair.Value))
                    _nameByZh[pair.Value] = pair.Key;
            }
        }

        /// <summary>按中文名 / 贴图名 / 贴图短名解析规范贴图名；供物品追踪输入使用。</summary>
        public bool TryResolve(string query, out string canonicalName, out string displayName)
        {
            canonicalName = "";
            displayName = "";
            string q = query?.Trim() ?? "";
            if (q.Length == 0) return false;

            if (_zhNames.TryGetValue(q, out string? zh) && !string.IsNullOrWhiteSpace(zh))
            {
                canonicalName = CanonicalName(q);
                displayName = zh;
                return true;
            }

            if (_nameByZh.TryGetValue(q, out string? byZh))
            {
                canonicalName = CanonicalName(byZh);
                displayName = DisplayName(canonicalName);
                return true;
            }

            // 模糊匹配：中文名包含关键词 / 贴图短名包含关键词
            foreach (KeyValuePair<string, string> pair in _zhNames)
            {
                if (pair.Value.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    TextureLabel(pair.Key).Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    canonicalName = CanonicalName(pair.Key);
                    displayName = DisplayName(canonicalName);
                    return true;
                }
            }

            return false;
        }

        /// <summary>所有可追踪物品（规范贴图名 + 中文名），用于 HUD 控制台搜索提示。</summary>
        public IReadOnlyList<KeyValuePair<string, string>> AllItems()
        {
            var list = new List<KeyValuePair<string, string>>(_zhNames.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in _zhNames)
            {
                string canonical = CanonicalName(pair.Key);
                if (!seen.Add(canonical)) continue;
                list.Add(new KeyValuePair<string, string>(canonical, DisplayName(canonical)));
            }
            return list;
        }

        /// <summary>物品中文名；字典里没有时退回可读的贴图名。</summary>
        public string DisplayName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            if (_zhNames.TryGetValue(name, out string? zh) && !string.IsNullOrWhiteSpace(zh))
                return zh;
            return TextureLabel(name);
        }

        /// <summary>去掉前缀 / 后缀后的贴图短名（用于副标题显示）。</summary>
        public static string TextureLabel(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string s = name;
            if (s.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
            if (s.StartsWith("INVENTORY_default:", StringComparison.OrdinalIgnoreCase)) s = s["INVENTORY_default:".Length..];
            else if (s.StartsWith("INVENTORY_", StringComparison.OrdinalIgnoreCase)) s = s["INVENTORY_".Length..];
            else if (s.StartsWith("items_", StringComparison.OrdinalIgnoreCase)) s = s["items_".Length..];
            else if (s.StartsWith("tools_", StringComparison.OrdinalIgnoreCase)) s = s["tools_".Length..];
            if (s.EndsWith("_RTT", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
            return s;
        }

        /// <summary>
        /// 别名对 "A / B" 归一：优先 items_，其次 INVENTORY_default:，其次 INVENTORY_，最后取更短的名字。
        /// </summary>
        public static string CanonicalName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            if (!name.Contains(" / ")) return name.Trim();

            string[] parts = name.Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return name.Trim();

            string best = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                if (ComparePriority(parts[i], best) < 0) best = parts[i];
            }
            return best;
        }

        private static int ComparePriority(string a, string b)
        {
            int ka = PrefixRank(a), kb = PrefixRank(b);
            if (ka != kb) return ka.CompareTo(kb);
            if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
            return string.CompareOrdinal(a, b);
        }

        private static int PrefixRank(string name)
        {
            if (name.StartsWith("items_", StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.StartsWith("INVENTORY_default:", StringComparison.OrdinalIgnoreCase)) return 1;
            if (name.StartsWith("INVENTORY_", StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }

        /// <summary>按贴图名推断物品类别（与原型材料图表分类规则一致）。</summary>
        public static string Category(string name)
        {
            if (string.IsNullOrEmpty(name)) return OtherCategory;
            if (name.Contains("未识别")) return UnknownCategory;

            string s = name.ToLowerInvariant();

            if (s.Contains("drug_")) return "药剂";
            if (s.Contains("seed") || s.Contains("farming_plant") || s.Contains("gains")) return "种子/种植";
            if (s.Contains("spring") || s.Contains("firecracker") || s.Contains("newyear") || s.Contains("fireworks")
                || s.Contains("rose") || s.Contains("chinese_knot") || s.Contains("papercut")
                || s.Contains("hang_") || s.Contains("fu_"))
                return "节日/装饰";
            if (s.Contains("alchemy_mineral") || s.Contains("ore_") || s.Contains("mineralogy")
                || s.Contains("sky_dewdrop") || s.Contains("green_pyroxene") || s.Contains("dust_"))
                return "矿石/宝石";
            if (s.Contains("alchemy") || s.Contains("blood") || s.Contains("talon") || s.Contains("slurry")
                || s.Contains("tooth") || s.Contains("biology") || s.Contains("jewel") || s.Contains("scythe_material"))
                return "炼金/生物材料";
            if (s.Contains("dirt") || s.Contains("sign_wall") || s.Contains("chest_personal")) return "方块/家具";

            return OtherCategory;
        }

        /// <summary>按 99/组 备注：396 → "4组×99"；157 → "1组×99+58"；不足 99 返回空字符串。</summary>
        public static string GroupNote(int total)
        {
            if (total < StackSize) return "";
            int full = total / StackSize;
            int rem = total % StackSize;
            return rem == 0 ? $"{full}组×{StackSize}" : $"{full}组×{StackSize}+{rem}";
        }
    }
}
