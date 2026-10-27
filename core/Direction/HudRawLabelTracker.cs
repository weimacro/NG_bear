using System;
using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Direction
{
    /// <summary>
    /// 原始方向标签跟踪器（与防抖状态完全分离）。
    ///
    /// 职责：
    ///   - 记住「上一帧直接读到的标签」以及它连续出现了多少次；
    ///   - 每次原始标签发生变化时，产出一条 HudRawChangeEvent，
    ///     保留旧标签最后一次采集时间、新标签第一次采集时间、变化序号；
    ///   - 缓存最近的原始变化，供确认切换时回填「中间经过哪些标签」。
    ///
    /// 本类不做任何过滤：即使某个标签只出现过一帧，也会被记录并标记为不稳定。
    /// 是否采信由稳定器（HudLabelStabilizer）决定，两者状态互不影响。
    /// </summary>
    public sealed class HudRawLabelTracker
    {
        private const int MaxRecentChanges = 64;

        private readonly List<HudRawChangeEvent> _recent = new();
        private int _sequence;

        /// <summary>上一帧直接读到的原始标签（Unknown 表示还没有成功观测）</summary>
        public CompassLabel RawLabel { get; private set; } = CompassLabel.Unknown;

        /// <summary>原始标签最近一次被读到的观测</summary>
        public HudDirectionObservation? LastRawObservation { get; private set; }

        /// <summary>当前原始标签从第一次出现到现在被读到的次数</summary>
        public int RawRunLength { get; private set; }

        /// <summary>最近的原始变化（按时间顺序，最多 64 条）</summary>
        public IReadOnlyList<HudRawChangeEvent> RecentChanges => _recent;

        /// <summary>
        /// 送入一次观测。若原始标签发生变化则返回变化记录，否则返回 null。
        /// OCR 失败不会改变原始标签，也不会产生变化记录（失败次数由稳定器统计）。
        /// </summary>
        public HudRawChangeEvent? Push(HudDirectionObservation observation, bool previousWasStable)
        {
            if (observation == null || !observation.IsFound) return null;

            if (RawLabel == CompassLabel.Unknown)
            {
                RawLabel = observation.Label;
                LastRawObservation = observation;
                RawRunLength = 1;
                return null;
            }

            if (observation.Label == RawLabel)
            {
                LastRawObservation = observation;
                RawRunLength++;
                return null;
            }

            var change = new HudRawChangeEvent
            {
                Sequence = ++_sequence,
                PreviousLabel = RawLabel,
                NewLabel = observation.Label,
                PreviousObserved = LastRawObservation!,
                FirstNew = observation,
                PreviousObservationCount = RawRunLength,
                PreviousWasStable = previousWasStable
            };

            _recent.Add(change);
            if (_recent.Count > MaxRecentChanges)
                _recent.RemoveAt(0);

            RawLabel = observation.Label;
            LastRawObservation = observation;
            RawRunLength = 1;

            return change;
        }

        /// <summary>
        /// 取出 [fromCapturedMs, toCapturedMs] 区间内的原始变化。
        /// 用于确认切换时回填中间标签，避免后续校准误以为「没有经过中间方向」。
        /// </summary>
        public IReadOnlyList<HudRawChangeEvent> Between(long fromCapturedMs, long toCapturedMs)
            => _recent
                .Where(c => c.FirstNew.CapturedAtMs > fromCapturedMs &&
                            c.FirstNew.CapturedAtMs <= toCapturedMs)
                .ToList();

        public void Reset()
        {
            RawLabel = CompassLabel.Unknown;
            LastRawObservation = null;
            RawRunLength = 0;
            _recent.Clear();
            _sequence = 0;
        }
    }
}
