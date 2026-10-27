using System;

namespace NG_bear.core.Direction
{
    /// <summary>
    /// 标签稳定器输出。
    /// Initialized       首次获得有效标签（还没有绝对方向，只是知道区间）
    /// Transition        确认发生标签切换，携带最后一帧旧标签与第一帧新标签
    /// PendingRejected   本次观测使之前待确认的状态失效（被推翻 / 被第三个标签取代 / 超时 / 连续失败）
    /// PendingDiscarded  上一行成立时，附上被丢弃的待确认标签明细，不允许静默丢弃
    /// </summary>
    public sealed class HudStabilizerResult
    {
        public bool Initialized { get; init; }
        public HudTransitionEvent? Transition { get; init; }
        public bool PendingRejected { get; init; }
        public HudPendingDiscard? PendingDiscarded { get; init; }
    }

    /// <summary>
    /// 方向标签防抖 / 切换确认。
    ///
    /// 为什么需要：
    ///   单次 OCR 可能把「东」误读成「南」，也可能短暂识别失败。若直接把每次 OCR 结果
    ///   当成真实标签变化，绝对方向会被噪声反复重置。
    ///
    /// 规则：
    ///   1. 新标签必须连续出现 N 次（默认 2）才被确认；
    ///   2. 确认切换时，事件里的「新标签帧」取第一次出现的观测，而不是确认帧，
    ///      这样不会把确认等待时间算进转角区间；
    ///   3. 单次 OCR 失败不改变当前标签，只累计失败数；
    ///   4. 连续失败达到阈值时丢弃待确认状态；
    ///   5. 两次同标签观测间隔超过超时时间时，不视为连续确认。
    ///
    /// 重要：本类只决定「稳定状态」，不做任何原始观测的删除。
    /// 被取代的待确认标签（例如 东 → 南 → 西 中只出现一次的南）会通过
    /// PendingDiscarded 原样返回，由调用方记录为「短暂观测 / 待确认」。
    /// </summary>
    public sealed class HudLabelStabilizer
    {
        private readonly int _requiredConfirmations;
        private readonly int _pendingTimeoutMs;
        private readonly int _failResetCount;

        private CompassLabel _current = CompassLabel.Unknown;
        private HudDirectionObservation? _lastAccepted;

        private CompassLabel _pending = CompassLabel.Unknown;
        private int _pendingCount;
        private HudDirectionObservation? _pendingFirst;
        private HudDirectionObservation? _pendingLast;

        private int _failuresSinceOldLabel;
        private int _consecutiveFailures;

        public HudLabelStabilizer(
            int requiredConfirmations = DirectionSettings.HudLabelConfirmFrames,
            int pendingTimeoutMs = DirectionSettings.HudLabelPendingTimeoutMs,
            int failResetCount = DirectionSettings.HudFailResetCount)
        {
            _requiredConfirmations = Math.Max(1, requiredConfirmations);
            _pendingTimeoutMs = Math.Max(1, pendingTimeoutMs);
            _failResetCount = Math.Max(1, failResetCount);
        }

        public CompassLabel CurrentLabel => _current;

        /// <summary>最后一次与当前标签一致的观测（用于记录「最后一帧旧标签」）</summary>
        public HudDirectionObservation? LastAcceptedObservation => _lastAccepted;

        /// <summary>正在等待确认的标签（Unknown 表示没有）</summary>
        public CompassLabel PendingLabel => _pending;

        public HudStabilizerResult Push(HudDirectionObservation observation)
        {
            if (observation == null) return new HudStabilizerResult();

            if (!observation.IsFound)
            {
                _consecutiveFailures++;
                _failuresSinceOldLabel++;

                if (_consecutiveFailures >= _failResetCount && _pending != CompassLabel.Unknown)
                {
                    HudPendingDiscard discard = TakePending("ocr_failures");
                    return new HudStabilizerResult
                    {
                        PendingRejected = true,
                        PendingDiscarded = discard
                    };
                }

                return new HudStabilizerResult();
            }

            _consecutiveFailures = 0;

            // 首次有效标签：直接建立当前区间，不产生切换事件
            if (_current == CompassLabel.Unknown)
            {
                _current = observation.Label;
                _lastAccepted = observation;
                ClearPending();
                return new HudStabilizerResult { Initialized = true };
            }

            // 与当前标签一致：刷新「最后一帧旧标签」，并撤销未确认的相反标签
            if (observation.Label == _current)
            {
                _lastAccepted = observation;
                _failuresSinceOldLabel = 0;

                if (_pending != CompassLabel.Unknown)
                {
                    HudPendingDiscard discard = TakePending("reverted");
                    return new HudStabilizerResult
                    {
                        PendingRejected = true,
                        PendingDiscarded = discard
                    };
                }

                return new HudStabilizerResult();
            }

            // 待确认标签被第三个标签取代（例如 东 → 南 → 西 中只出现一次的南）：
            // 旧的待确认状态必须原样交出去，不能静默丢弃
            if (_pending != CompassLabel.Unknown && _pending != observation.Label)
            {
                HudPendingDiscard superseded = TakePending("superseded");

                _pending = observation.Label;
                _pendingCount = 1;
                _pendingFirst = observation;
                _pendingLast = observation;

                return new HudStabilizerResult
                {
                    PendingRejected = true,
                    PendingDiscarded = superseded
                };
            }

            // 之前没有任何待确认标签：从这一帧开始计数
            if (_pending == CompassLabel.Unknown)
            {
                _pending = observation.Label;
                _pendingCount = 1;
                _pendingFirst = observation;
                _pendingLast = observation;

                return new HudStabilizerResult();
            }

            // 同标签但间隔过久：前一次观测不能作为「第一帧新标签」
            if (_pendingFirst != null &&
                observation.CapturedAtMs - _pendingFirst.CapturedAtMs > _pendingTimeoutMs)
            {
                HudPendingDiscard timedOut = TakePending("timeout");

                _pending = observation.Label;
                _pendingCount = 1;
                _pendingFirst = observation;
                _pendingLast = observation;

                return new HudStabilizerResult
                {
                    PendingRejected = true,
                    PendingDiscarded = timedOut
                };
            }

            _pendingCount++;
            _pendingLast = observation;

            if (_pendingCount < _requiredConfirmations)
                return new HudStabilizerResult();

            // 确认切换：旧标签取最后一次观测，新标签取第一次观测
            var transition = new HudTransitionEvent(
                _lastAccepted!,
                _pendingFirst!,
                _failuresSinceOldLabel);

            _current = observation.Label;
            _lastAccepted = observation;
            _failuresSinceOldLabel = 0;
            ClearPending();

            return new HudStabilizerResult { Transition = transition };
        }

        /// <summary>取出待确认标签明细并清空待确认状态。</summary>
        private HudPendingDiscard TakePending(string reason)
        {
            HudPendingDiscard discard = new()
            {
                Label = _pending,
                FirstObservation = _pendingFirst ?? _pendingLast!,
                LastObservation = _pendingLast ?? _pendingFirst!,
                ObservationCount = _pendingCount,
                Reason = reason
            };

            ClearPending();
            return discard;
        }

        private void ClearPending()
        {
            _pending = CompassLabel.Unknown;
            _pendingCount = 0;
            _pendingFirst = null;
            _pendingLast = null;
        }
    }
}
