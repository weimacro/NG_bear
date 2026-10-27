using System;
using System.Collections.Generic;

namespace NG_bear.core.Direction.Visual
{
    /// <summary>
    /// 实机测试阶段标记（纯逻辑）。
    ///
    /// 为什么需要：只有把日志按「静止 / 慢左 / 慢右 / 快甩 / 资源」分段，
    /// 才能判断某次无效或某次漂移发生在哪个测试阶段，而不是混在一起猜。
    ///
    /// 这里只保存「当前阶段标签」，由监控循环在按键时切换；
    /// 不改任何判定逻辑，也不产生方向数据。
    /// </summary>
    public sealed class VisualPhaseMarker
    {
        public const string NoPhase = "未标记";

        /// <summary>默认测试阶段顺序，与关卡说明一致。</summary>
        public static readonly IReadOnlyList<string> DefaultPhases = new[]
        {
            "静止30s",
            "慢左1", "慢右1",
            "慢左2", "慢右2",
            "慢左3", "慢右3",
            "快甩1", "快甩2",
            "资源5min"
        };

        private readonly IReadOnlyList<string> _phases;

        public VisualPhaseMarker(IReadOnlyList<string>? phases = null)
        {
            _phases = phases ?? DefaultPhases;
            Index = -1;
        }

        /// <summary>当前阶段序号；-1 表示未标记</summary>
        public int Index { get; private set; }

        public string Label => Index < 0 || Index >= _phases.Count ? NoPhase : _phases[Index];

        public int Count => _phases.Count;

        /// <summary>切到下一阶段；走完一轮回到「未标记」。</summary>
        public string Next()
        {
            Index = Index + 1 >= _phases.Count ? -1 : Index + 1;
            return Label;
        }

        public void Reset() => Index = -1;
    }
}
