using System.Drawing;
using System.Globalization;
using System.Text;
using NG_bear.core.Logging;

namespace NG_bear.core.Direction
{
    /// <summary>
    /// 方向模块的结构化日志工具。
    ///
    /// 目的：方向问题靠肉眼看箭头无法排查，必须能从日志回答
    /// 「这次角度变化依据的是 HUD、视觉还是坐标」「为什么拒绝了这次更新」。
    /// 输出格式固定为 key=value，方便后续脚本或诊断面板解析。
    /// </summary>
    public static class DirectionLog
    {
        public static void Detail(ILogService log, string evt, params (string Key, object? Value)[] fields)
        {
            var builder = new StringBuilder("evt=").Append(evt);
            foreach (var (key, value) in fields)
            {
                builder.Append(' ').Append(key).Append('=').Append(Format(value));
            }

            log.Detail("方向", builder.ToString());
        }

        /// <summary>
        /// OCR 置信度专用格式：固定四位小数。
        ///
        /// 旧日志出现过 conf=1，是因为通用格式只保留两位小数，0.9996 被舍入成 1，
        /// 容易被误读成「固定写死 1 的成功标记」。这里不复用通用格式，
        /// 保证 0.9996 与 1.0000 能区分开。
        /// </summary>
        public static string FormatConfidence(float confidence)
            => confidence.ToString("0.0000", CultureInfo.InvariantCulture);

        private static string Format(object? value) => value switch
        {
            null => "none",
            double d => d.ToString("0.####", CultureInfo.InvariantCulture),
            float f => f.ToString("0.####", CultureInfo.InvariantCulture),
            bool b => b ? "1" : "0",
            Rectangle rect => $"({rect.X},{rect.Y},{rect.Width},{rect.Height})",
            _ => value.ToString() ?? "none"
        };
    }
}
