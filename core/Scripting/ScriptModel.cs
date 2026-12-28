using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace NG_bear.core.Scripting
{
    /// <summary>
    /// 一份脚本：块树 + 名称。这个对象就是磁盘上 scripts\*.json 的内容，
    /// 编辑器只改它、执行器只读它，中间不再有第二份模型。
    /// </summary>
    public sealed class ScriptDocument
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");

        public string Name { get; set; } = "未命名脚本";

        public string Description { get; set; } = "";

        /// <summary>最后保存时间（ISO 8601），列表排序用。</summary>
        public string UpdatedAt { get; set; } = "";

        public List<ScriptNode> Blocks { get; set; } = new();

        /// <summary>整棵树的块数量（含子块），列表里显示规模用。</summary>
        public int CountBlocks() => Count(Blocks);

        private static int Count(List<ScriptNode> nodes)
        {
            int total = 0;
            foreach (ScriptNode node in nodes)
            {
                total++;
                total += Count(node.Children);
                total += Count(node.ElseChildren);
            }

            return total;
        }
    }

    /// <summary>
    /// 一个脚本块。参数统一放 Params（键值都是字符串），
    /// 这样新增能力只改清单、不改脚本文件结构，旧脚本不会因为加字段而读不出来。
    /// 参数的含义见 <see cref="ScriptCatalog"/>。
    /// </summary>
    public sealed class ScriptNode
    {
        public string Id { get; set; } = NewId();

        public string Kind { get; set; } = ScriptCatalog.Wait;

        public Dictionary<string, string> Params { get; set; } = new();

        /// <summary>条件块（等待条件 / 条件分支 / 循环）使用的判定条件。</summary>
        public ScriptCondition? Condition { get; set; }

        /// <summary>真分支 / 循环体。</summary>
        public List<ScriptNode> Children { get; set; } = new();

        /// <summary>假分支（仅条件分支块使用）。</summary>
        public List<ScriptNode> ElseChildren { get; set; } = new();

        public string Get(string key, string fallback = "")
            => Params.TryGetValue(key, out string? value) ? value : fallback;

        public int GetInt(string key, int fallback)
            => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value : fallback;

        public double GetDouble(string key, double fallback)
            => double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value : fallback;

        public bool GetBool(string key, bool fallback)
            => bool.TryParse(Get(key), out bool value) ? value : fallback;

        public void Set(string key, string value) => Params[key] = value;

        public void Set(string key, int value) => Params[key] = value.ToString(CultureInfo.InvariantCulture);

        public void Set(string key, double value) => Params[key] = value.ToString("0.###", CultureInfo.InvariantCulture);

        public void Set(string key, bool value) => Params[key] = value ? "true" : "false";

        internal static string NewId() => Guid.NewGuid().ToString("N")[..8];
    }

    /// <summary>条件：等待条件、条件分支、循环都复用同一套判定。</summary>
    public sealed class ScriptCondition
    {
        public string Kind { get; set; } = ScriptCatalog.TemplateCondition;

        public Dictionary<string, string> Params { get; set; } = new();

        public string Get(string key, string fallback = "")
            => Params.TryGetValue(key, out string? value) ? value : fallback;

        public int GetInt(string key, int fallback)
            => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value : fallback;

        public double GetDouble(string key, double fallback)
            => double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value : fallback;

        public void Set(string key, string value) => Params[key] = value;
    }

    /// <summary>
    /// 相对客户区的比例矩形（0~1）。脚本里所有 ROI 都用这一种表示，
    /// 换分辨率不用改脚本；命中坐标仍按当前帧像素换算。
    /// </summary>
    public readonly struct ScriptRoi
    {
        public ScriptRoi(float x, float y, float width, float height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public float X { get; }
        public float Y { get; }
        public float Width { get; }
        public float Height { get; }

        /// <summary>整个客户区。</summary>
        public static ScriptRoi Full => new(0f, 0f, 1f, 1f);

        public bool IsFullFrame
            => X <= 0.0001f && Y <= 0.0001f && Width >= 0.9999f && Height >= 0.9999f;

        public RectangleF ToRectangleF() => new(X, Y, Width, Height);

        public static ScriptRoi Parse(string? text, ScriptRoi fallback)
            => TryParse(text, out ScriptRoi roi) ? roi : fallback;

        public static bool TryParse(string? text, out ScriptRoi roi)
        {
            roi = Full;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string[] parts = text.Split(',');
            if (parts.Length != 4) return false;

            if (!TryNumber(parts[0], out float x) || !TryNumber(parts[1], out float y)
                || !TryNumber(parts[2], out float w) || !TryNumber(parts[3], out float h))
                return false;

            if (w <= 0 || h <= 0) return false;

            roi = new ScriptRoi(
                Math.Clamp(x, 0f, 1f),
                Math.Clamp(y, 0f, 1f),
                Math.Clamp(w, 0.001f, 1f),
                Math.Clamp(h, 0.001f, 1f));
            return true;
        }

        private static bool TryNumber(string text, out float value)
            => float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        public override string ToString()
            => string.Create(CultureInfo.InvariantCulture, $"{X:0.###},{Y:0.###},{Width:0.###},{Height:0.###}");
    }
}
