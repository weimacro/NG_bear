using System;
using System.Globalization;
using System.IO;

namespace NG_bear.Tests.Offline
{
    /// <summary>
    /// 测试指标输出：把「符号一致率、幅度差异、漂移、样本数、资源指标」等
    /// 写成 key=value 行，供 scripts/run-tests.ps1 汇总成机器可读 + 人类可读报告。
    ///
    /// 路径来自环境变量 NG_BEAR_TEST_METRICS；缺省写在测试输出目录。
    /// 测试之间互不依赖，指标只做追加，不做断言。
    /// </summary>
    public static class MetricsRecorder
    {
        private static readonly object Gate = new();

        private static string FilePath =>
            Environment.GetEnvironmentVariable("NG_BEAR_TEST_METRICS")
            ?? Path.Combine(AppContext.BaseDirectory, "test-metrics.txt");

        public static void Record(string key, object? value)
        {
            try
            {
                string text = value switch
                {
                    null => "null",
                    double d => d.ToString("R", CultureInfo.InvariantCulture),
                    float f => f.ToString("R", CultureInfo.InvariantCulture),
                    bool b => b ? "1" : "0",
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => value.ToString() ?? ""
                };

                lock (Gate)
                {
                    File.AppendAllText(FilePath, key + "=" + text + Environment.NewLine);
                }
            }
            catch
            {
                // 指标写入失败不应让测试失败
            }
        }
    }
}
