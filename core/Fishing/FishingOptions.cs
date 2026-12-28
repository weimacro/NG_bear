using System;

namespace NG_bear.core.Fishing
{
    /// <summary>
    /// 钓鱼时序参数模型：把「等上钩」「收杆」两个超时收成一份可持久化的配置。
    ///
    /// 只描述参数本身，不关心由谁使用：半自动（实时触发页）自己存一份，
    /// 全自动（独立任务页）在启动时按页面上的值传一份，互不影响。
    /// 所有入口都先 <see cref="Normalized"/>，界面填错或配置文件被手改都不会
    /// 让任务立刻判失败或无限等待。
    /// </summary>
    public sealed record FishingOptions
    {
        /// <summary>超时下限：3 秒。</summary>
        public const int MinTimeoutMs = 3000;

        /// <summary>超时上限：300 秒。</summary>
        public const int MaxTimeoutMs = 300_000;

        public const int DefaultBiteTimeoutMs = 30_000;
        public const int DefaultReelTimeoutMs = 20_000;

        /// <summary>抛竿后等待上钩的上限（毫秒）。</summary>
        public int BiteTimeoutMs { get; init; } = DefaultBiteTimeoutMs;

        /// <summary>上钩后持续收杆的上限（毫秒）。</summary>
        public int ReelTimeoutMs { get; init; } = DefaultReelTimeoutMs;

        /// <summary>把两个超时夹取到允许范围，返回一份新的参数。</summary>
        public FishingOptions Normalized() => new()
        {
            BiteTimeoutMs = Math.Clamp(BiteTimeoutMs, MinTimeoutMs, MaxTimeoutMs),
            ReelTimeoutMs = Math.Clamp(ReelTimeoutMs, MinTimeoutMs, MaxTimeoutMs),
        };
    }
}
