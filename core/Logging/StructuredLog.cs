using System.Globalization;
using System.Text;
using NG_bear.core.Logging;

namespace NG_bear.core.Logging
{
    /// <summary>
    /// 输入链路的结构化日志工具：输出格式固定为 key=value，方便脚本或诊断面板解析。
    /// 例：evt=input_bg_key hwnd=... vk=87 scan=17 hold_ms=120 fg=1
    /// </summary>
    public static class StructuredLog
    {
        public static void Detail(ILogService log, string evt, params (string Key, object? Value)[] fields)
        {
            var builder = new StringBuilder("evt=").Append(evt);
            foreach (var (key, value) in fields)
            {
                builder.Append(' ').Append(key).Append('=').Append(Format(value));
            }

            log.Detail("输入", builder.ToString());
        }

        private static string Format(object? value) => value switch
        {
            null => "none",
            double d => d.ToString("0.####", CultureInfo.InvariantCulture),
            float f => f.ToString("0.####", CultureInfo.InvariantCulture),
            bool b => b ? "1" : "0",
            _ => value.ToString() ?? "none"
        };
    }
}
