using System;

namespace NG_bear.core.Direction.Visual
{
    /// <summary>一段转向的方向（从镜头视角描述，不是画面内容移动方向）。</summary>
    public enum VisualTurnDirection
    {
        /// <summary>镜头向左转：画面内容向右移动（ShiftNorm 为正）</summary>
        Left,

        /// <summary>镜头向右转：画面内容向左移动（ShiftNorm 为负）</summary>
        Right,

        /// <summary>基本静止</summary>
        Still
    }

    /// <summary>一段连续的转向/静止记录。</summary>
    public sealed class VisualTurnSegment
    {
        public int Id { get; init; }
        public VisualTurnDirection Direction { get; init; }
        public long StartMs { get; init; }
        public long EndMs { get; init; }
        public int ValidFrames { get; init; }

        /// <summary>该段内累计的位移比例（正=内容向右）</summary>
        public double ShiftNormSum { get; init; }

        /// <summary>段结束原因：direction_change / idle_gap / stopped / paused / frame_gap</summary>
        public string EndReason { get; init; } = "";

        public long DurationMs => EndMs - StartMs;

        public string DirectionText => Direction switch
        {
            VisualTurnDirection.Left => "左",
            VisualTurnDirection.Right => "右",
            _ => "静止"
        };
    }

    /// <summary>
    /// 转向分段器（纯逻辑，不依赖 OpenCV）。
    ///
    /// 目的：让日志能回答「这一段是左转、右转还是静止，累计变化多少」。
    /// 只用于可读性与复核：不改变验收门槛、不换算角度、无效帧不参与。
    ///
    /// 防碎片化设计（本次修正重点）：
    ///   1. 方向分类基于位移的指数平滑（EMA），单帧噪声不会翻转方向；
    ///   2. 判定带滞回：从静止进入转向需要较大的位移，已处于转向时只需较小的位移维持；
    ///   3. 方向切换要求「连续 N 帧」同时满足：EMA 方向一致 + 最近 N 个原始位移方向一致，
    ///      因此单个尖峰不会凭空造出一段转向；
    ///   4. 帧间隔超时无论方向是否变化都会收段，避免把两次独立的转动拼成一段。
    /// </summary>
    public sealed class VisualTurnSegmentTracker
    {
        private readonly double _enterNorm;
        private readonly double _stillNorm;
        private readonly double _emaAlpha;
        private readonly int _confirmFrames;
        private readonly long _idleTimeoutMs;
        private readonly long _stillMinReportMs;

        private VisualTurnSegment? _current;
        private long _lastValidMs;
        private double _shiftSum;
        private int _validFrames;
        private int _segmentSeq;

        private double? _ema;
        private VisualTurnDirection? _candidate;
        private int _candidateCount;

        // 最近 N 个原始位移：用于拒绝「单帧尖峰」造成的假转向
        private readonly double[] _recentRaw;
        private int _recentIndex;
        private int _recentCount;

        public VisualTurnSegmentTracker(
            double enterNorm = DirectionSettings.VisualTurnEnterShiftNorm,
            double stillNorm = DirectionSettings.VisualStillShiftNorm,
            double emaAlpha = DirectionSettings.VisualTurnEmaAlpha,
            int confirmFrames = DirectionSettings.VisualTurnConfirmFrames,
            long idleTimeoutMs = DirectionSettings.VisualTurnGapTimeoutMs,
            long stillMinReportMs = DirectionSettings.VisualStillReportMinMs)
        {
            _enterNorm = Math.Max(0.0, enterNorm);
            _stillNorm = Math.Max(0.0, Math.Min(stillNorm, _enterNorm));
            _emaAlpha = Math.Clamp(emaAlpha, 0.05, 1.0);
            _confirmFrames = Math.Max(1, confirmFrames);
            _idleTimeoutMs = Math.Max(1, idleTimeoutMs);
            _stillMinReportMs = Math.Max(0, stillMinReportMs);
            _recentRaw = new double[_confirmFrames];
        }

        public VisualTurnDirection? CurrentDirection => _current?.Direction;

        /// <summary>送入一帧。若因此结束上一段，返回该段记录。</summary>
        public VisualTurnSegment? Push(long timeMs, double shiftNorm, bool valid)
        {
            // 无效帧不代表「静止」：不累计、不平滑、不结束当前段，交由间隔超时自然收尾
            if (!valid) return null;

            _ema = _ema.HasValue
                ? _emaAlpha * shiftNorm + (1.0 - _emaAlpha) * _ema.Value
                : shiftNorm;

            PushRecent(shiftNorm);

            VisualTurnDirection candidate = Classify(_ema.Value, _current?.Direction);
            VisualTurnSegment? closed = null;

            if (_current == null)
            {
                // 静止可以立即建段；转向必须先确认，避免第一帧噪声就产生一个假转向段
                if (candidate == VisualTurnDirection.Still)
                {
                    BeginSegment(candidate, timeMs);
                    ResetCandidate(candidate);
                }
                else if (ShouldSwitch(candidate))
                {
                    BeginSegment(candidate, timeMs);
                    ResetCandidate(candidate);
                }
                else
                {
                    _lastValidMs = timeMs;
                    return null;
                }
            }
            else if (timeMs - _lastValidMs > _idleTimeoutMs)
            {
                // 间隔过长：不管方向是否相同都要收段，否则两次独立转动会被拼在一起
                closed = Close(timeMs, "idle_gap");
                BeginSegment(candidate, timeMs);
                ResetCandidate(candidate);
            }
            else if (candidate != _current.Direction && ShouldSwitch(candidate))
            {
                closed = Close(timeMs, "direction_change");
                BeginSegment(candidate, timeMs);
                ResetCandidate(candidate);
            }
            else if (candidate == _current.Direction)
            {
                ResetCandidate(candidate);
            }

            Accumulate(shiftNorm, timeMs);
            return Filter(closed);
        }

        /// <summary>外部停止/暂停时结束当前段，并清空平滑状态。</summary>
        public VisualTurnSegment? Flush(long timeMs, string reason)
        {
            VisualTurnSegment? closed = _current == null ? null : Close(timeMs, reason);

            _current = null;
            _ema = null;
            _candidate = null;
            _candidateCount = 0;
            _recentCount = 0;
            _recentIndex = 0;

            return Filter(closed);
        }

        /// <summary>
        /// 切换需要同时满足：
        ///   - 候选方向连续 N 帧成立；
        ///   - 最近 N 个原始位移都指向同一方向（单帧尖峰不满足）。
        /// </summary>
        private bool ShouldSwitch(VisualTurnDirection candidate)
        {
            if (_candidate != candidate)
            {
                _candidate = candidate;
                _candidateCount = 1;
            }
            else
            {
                _candidateCount++;
            }

            return _candidateCount >= _confirmFrames && RecentRawMatch(candidate);
        }

        private bool RecentRawMatch(VisualTurnDirection direction)
        {
            if (_recentCount < _confirmFrames) return false;

            for (int i = 0; i < _recentCount; i++)
            {
                double value = _recentRaw[i];

                switch (direction)
                {
                    case VisualTurnDirection.Left:
                        if (value <= _stillNorm) return false;
                        break;
                    case VisualTurnDirection.Right:
                        if (value >= -_stillNorm) return false;
                        break;
                    default:
                        if (Math.Abs(value) > _enterNorm) return false;
                        break;
                }
            }

            return true;
        }

        private void PushRecent(double shiftNorm)
        {
            _recentRaw[_recentIndex] = shiftNorm;
            _recentIndex = (_recentIndex + 1) % _confirmFrames;
            if (_recentCount < _confirmFrames) _recentCount++;
        }

        private void ResetCandidate(VisualTurnDirection candidate)
        {
            _candidate = candidate;
            _candidateCount = 0;
        }

        private void BeginSegment(VisualTurnDirection direction, long timeMs)
        {
            _current = new VisualTurnSegment
            {
                Id = _segmentSeq,
                Direction = direction,
                StartMs = timeMs,
                EndMs = timeMs,
                ValidFrames = 0,
                ShiftNormSum = 0.0,
                EndReason = ""
            };

            _shiftSum = 0.0;
            _validFrames = 0;
        }

        private void Accumulate(double shiftNorm, long timeMs)
        {
            // 只累计与本段方向一致（或接近 0）的帧：反向帧属于下一段，
            // 否则「左转」段里会混进负位移，导致 dir 与 sum_norm 符号相反（快甩时最明显）。
            bool sameDirection =
                _current == null ||
                _current.Direction == VisualTurnDirection.Still ||
                (_current.Direction == VisualTurnDirection.Left && shiftNorm >= -_stillNorm) ||
                (_current.Direction == VisualTurnDirection.Right && shiftNorm <= _stillNorm);

            if (sameDirection)
            {
                _shiftSum += shiftNorm;
                _validFrames++;
            }

            // 无论是否计入本段，时间都要推进，否则会被误判成「间隔过长」
            _lastValidMs = timeMs;
        }

        private VisualTurnSegment Close(long endMs, string reason)
        {
            _segmentSeq++;

            return new VisualTurnSegment
            {
                Id = _current!.Id,
                Direction = _current.Direction,
                StartMs = _current.StartMs,
                EndMs = endMs,
                ValidFrames = _validFrames,
                ShiftNormSum = _shiftSum,
                EndReason = reason
            };
        }

        /// <summary>静止段太短不输出，避免每帧都生成一条噪声记录。</summary>
        private VisualTurnSegment? Filter(VisualTurnSegment? segment)
        {
            if (segment == null) return null;

            if (segment.Direction == VisualTurnDirection.Still &&
                segment.DurationMs < _stillMinReportMs)
            {
                return null;
            }

            return segment;
        }

        /// <summary>
        /// 带滞回的分类：离开静止需要较大的位移，已处于转向时只需较小的位移维持，
        /// 这样在阈值附近不会来回抖动。
        /// </summary>
        private VisualTurnDirection Classify(double smoothedShift, VisualTurnDirection? current)
        {
            if (current == VisualTurnDirection.Left)
            {
                if (smoothedShift > _stillNorm) return VisualTurnDirection.Left;
                if (smoothedShift < -_enterNorm) return VisualTurnDirection.Right;
                return VisualTurnDirection.Still;
            }

            if (current == VisualTurnDirection.Right)
            {
                if (smoothedShift < -_stillNorm) return VisualTurnDirection.Right;
                if (smoothedShift > _enterNorm) return VisualTurnDirection.Left;
                return VisualTurnDirection.Still;
            }

            if (smoothedShift > _enterNorm) return VisualTurnDirection.Left;
            if (smoothedShift < -_enterNorm) return VisualTurnDirection.Right;
            return VisualTurnDirection.Still;
        }
    }
}
