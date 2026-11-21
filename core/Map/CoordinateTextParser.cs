using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace NG_bear.core.Map
{
    /// <summary>
    /// 坐标文本解析（纯逻辑，便于单测）。
    ///
    /// 坐标条实际文本形如：`米德加德·1 (4676, 4, 2412)`，
    /// 但 Paddle 行识别结果经常丢逗号：实测同一帧会输出 `米德加德·1(4676,42412)`，
    /// 只剩 2 个数字串。旧的「取最后 3 个数字串」逻辑会直接整帧丢弃，
    /// 所以这里优先按括号结构解析，并对「两个数字粘连」做一次拆分修复。
    ///
    /// 数字顺序与游戏显示一致：括号内依次是 X（平面）、Z（高度）、Y（平面）。
    /// </summary>
    public static class CoordinateTextParser
    {
        /// <summary>X / Y 是平面坐标（0~9999），Z 是高度（最多三位）。</summary>
        public static bool IsInRange(int x, int z, int y)
            => x >= 0 && x <= 9999
               && y >= 0 && y <= 9999
               && Math.Abs(z) <= 999;

        /// <summary>
        /// 解析一行坐标文本。失败返回 false（调用方整帧丢弃）。
        /// </summary>
        public static bool TryParse(string text, out int x, out int z, out int y)
        {
            x = 0;
            z = 0;
            y = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            // 1) 优先解析括号里的坐标组：括号是最稳定的结构，世界名/编号都在括号外。
            //    括号存在但解析不出来时直接判定本帧失败，不再退回整段兜底——
            //    否则括号外的世界编号（如「米德加德·1」里的 1）会被当成 X 喂出错误坐标。
            Match parenthesized = Regex.Match(text, @"[（(]([^）)]*)[）)]");
            if (parenthesized.Success)
            {
                List<string> numbers = MatchNumbers(parenthesized.Groups[1].Value);

                if (numbers.Count >= 3)
                {
                    // 世界编号偶尔会被连写进括号，取最后 3 段
                    int start = numbers.Count - 3;
                    if (TryParseInt(numbers[start], out x)
                        && TryParseInt(numbers[start + 1], out z)
                        && TryParseInt(numbers[start + 2], out y)
                        && IsInRange(x, z, y))
                    {
                        return true;
                    }
                }
                else if (numbers.Count == 2)
                {
                    // 逗号丢失：两个数字串粘连。
                    //   - 首段合法（≤9999）、尾段至少 2 位 → 尾段是「高度+平面坐标」粘连，优先在尾段拆；
                    //   - 首段超过 9999 → 首段是「X+高度」粘连，在首段拆、尾段直接当 Y；
                    //   - 其余情况（如只有单个数字的尾段）视为漏读，整帧丢弃，宁可少识别也不喂错坐标。
                    if (TryParseInt(numbers[0], out int first)
                        && TryParseInt(numbers[1], out int second))
                    {
                        if (first <= 9999
                            && numbers[1].TrimStart('+').Length >= 2
                            && TrySplitTail(second, out z, out y)
                            && IsInRange(first, z, y))
                        {
                            x = first;
                            return true;
                        }

                        if (first > 9999
                            && TrySplitHead(first, out x, out z)
                            && second <= 9999)
                        {
                            y = second;
                            return true;
                        }
                    }
                }

                x = 0;
                z = 0;
                y = 0;
                return false;
            }

            // 2) 兜底：整段文本取最后 3 个数字串（兼容没有括号的旧格式）
            List<string> all = MatchNumbers(text);
            if (all.Count >= 3)
            {
                int start = all.Count - 3;
                if (TryParseInt(all[start], out x)
                    && TryParseInt(all[start + 1], out z)
                    && TryParseInt(all[start + 2], out y)
                    && IsInRange(x, z, y))
                {
                    return true;
                }
            }

            x = 0;
            z = 0;
            y = 0;
            return false;
        }

        /// <summary>把粘连的尾段拆成 (Z, Y)：如 "42412" → (4, 2412)，优先让 Y 取 4 位。</summary>
        private static bool TrySplitTail(int merged, out int z, out int y)
        {
            z = 0;
            y = 0;
            string digits = Math.Abs(merged).ToString();

            // Z 最多 3 位，Y 是平面坐标（最多 4 位）；优先给 Y 最多的位数
            for (int yLen = Math.Min(4, digits.Length - 1); yLen >= 1; yLen--)
            {
                int zLen = digits.Length - yLen;
                if (zLen < 1 || zLen > 3) continue;

                if (int.TryParse(digits.Substring(0, zLen), out int candidateZ)
                    && int.TryParse(digits.Substring(zLen), out int candidateY)
                    && candidateZ <= 999
                    && candidateY <= 9999)
                {
                    z = candidateZ;
                    y = candidateY;
                    return true;
                }
            }

            return false;
        }

        /// <summary>把粘连的首段拆成 (X, Z)：如 "46764" → (4676, 4)。</summary>
        private static bool TrySplitHead(int merged, out int x, out int z)
        {
            x = 0;
            z = 0;
            string digits = Math.Abs(merged).ToString();

            for (int zLen = 1; zLen <= Math.Min(3, digits.Length - 1); zLen++)
            {
                if (int.TryParse(digits.Substring(0, digits.Length - zLen), out int candidateX)
                    && int.TryParse(digits.Substring(digits.Length - zLen), out int candidateZ)
                    && candidateX <= 9999
                    && candidateZ <= 999)
                {
                    x = candidateX;
                    z = candidateZ;
                    return true;
                }
            }

            return false;
        }

        private static List<string> MatchNumbers(string text)
        {
            var result = new List<string>();
            foreach (Match match in Regex.Matches(text, @"[-−]?\d+"))
                result.Add(match.Value);
            return result;
        }

        /// <summary>兼容 OCR 输出的全角负号 / 减号（−）。</summary>
        private static bool TryParseInt(string text, out int value)
        {
            text = text.Replace('−', '-').Replace('－', '-');
            return int.TryParse(text, out value);
        }
    }
}
