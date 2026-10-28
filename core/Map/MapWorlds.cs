using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Map
{
    /// <summary>
    /// 标点界面的世界目录：世界名与编号规则。
    /// 世界名和 CoordinateRecognizer 的 OCR 关键词保持一致，识别到哪个世界就能在哪个世界下建标点。
    /// 编号规则按游戏设定：主世界 1-60 必选；其余世界 1-5，且多一个「不限制」选项。
    /// </summary>
    public static class MapWorlds
    {
        public const string MainWorldName = "主世界";
        public const int MainWorldMaxNumber = 60;
        public const int OtherWorldMaxNumber = 5;

        // 编号 0 表示「不限制」：只有非主世界会用到
        public const int NoNumberLimit = 0;

        public static readonly IReadOnlyList<string> Names = new[]
        {
            "天空之城", "主世界", "暮色森林", "极寒之境", "炽热大陆", "遗忘之境",
            "米德加德", "无界之地", "艾芙海姆", "尼伯龙根", "无尽之海", "群星之界"
        };

        public static int MaxNumber(string worldName)
        {
            return worldName == MainWorldName ? MainWorldMaxNumber : OtherWorldMaxNumber;
        }

        /// <summary>
        /// 各世界的地图边长（坐标范围 0..Size）。没有单独配置的世界按 10000 处理。
        /// 标点预览和地图 HUD 都用这个值做坐标 → 像素换算。
        /// </summary>
        public static double MapSize(string worldName)
        {
            return worldName switch
            {
                "天空之城" => 1000,
                "无界之地" => 2500,
                _ => 10000
            };
        }

        /// <summary>切换世界时的默认编号：主世界选 1，其他世界默认「不限制」</summary>
        public static int DefaultNumber(string worldName)
        {
            return worldName == MainWorldName ? 1 : NoNumberLimit;
        }

        /// <summary>主世界只给 1-60；其他世界先给「不限制」，再给 1-5</summary>
        public static List<NumberOption> CreateNumberOptions(string worldName)
        {
            var options = new List<NumberOption>();

            if (worldName != MainWorldName)
                options.Add(new NumberOption(NoNumberLimit));

            options.AddRange(Enumerable.Range(1, MaxNumber(worldName)).Select(n => new NumberOption(n)));
            return options;
        }

        /// <summary>
        /// 编号下拉选项。下拉框默认显示 ToString()，所以 0 显示成「不限制」，
        /// 其余直接显示数字；重写 Equals 是为了能按值选中列表里的实例。
        /// </summary>
        public sealed class NumberOption
        {
            public int Value { get; }

            public NumberOption(int value)
            {
                Value = value;
            }

            public override string ToString()
            {
                return Value == NoNumberLimit ? "不限制" : Value.ToString();
            }

            public override bool Equals(object? obj)
            {
                return obj is NumberOption other && other.Value == Value;
            }

            public override int GetHashCode()
            {
                return Value;
            }
        }
    }
}
