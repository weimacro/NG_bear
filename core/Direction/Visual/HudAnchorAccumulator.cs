using System;

namespace NG_bear.core.Direction.Visual
{
    /// <summary>
    /// 一次 HUD 锚点的累计位移读数 + 该区间内的帧统计。
    /// 帧统计用于判断这个区间能否作为标定样本（混合运动/大位移/高残差必须为 0）。
    /// </summary>
    public readonly record struct HudAnchorDelta(
        double? Before,
        double After,
        double? Delta,
        bool HasPrevious,
        int Frames = 0,
        int InvalidFrames = 0,
        int MixedMotionFrames = 0,
        int LargeShiftFrames = 0,
        int HighResidualFrames = 0,
        long BeforeMs = 0,
        long AfterMs = 0,
        long DurationMs = 0)
    {
        public int ValidFrames => Math.Max(0, Frames - InvalidFrames);
    }

    /// <summary>
    /// HUD 锚点读数器：累计位移差 + 区间帧统计（线程安全）。
    ///
    /// 为什么不能只看 acc_norm：它是「自基准帧以来」的累计量，
    /// 两次锚点之间的真实变化是差值。只有比较同一标签对的 anchor_delta_norm，
    /// 才能判断像素位移与真实转角是否成比例。
    ///
    /// 基准被重置（暂停、重建基准帧、帧间隔过长）时必须 Reset，
    /// 否则跨重置算出的差值会把「归零」当成一次巨大转向；同时区间统计也作废。
    /// </summary>
    public sealed class HudAnchorAccumulator
    {
        private readonly object _gate = new();

        private double? _last;
        private long _lastMs;
        private int _frames;
        private int _invalidFrames;
        private int _mixedMotionFrames;
        private int _largeShiftFrames;
        private int _highResidualFrames;

        /// <summary>累计一帧的拒绝原因（"ok" 表示有效帧）。由光流线程调用。</summary>
        public void NoteFrame(string rejectReason)
        {
            lock (_gate)
            {
                _frames++;

                switch (rejectReason)
                {
                    case "ok":
                        break;
                    case "mixed_motion":
                        _invalidFrames++;
                        _mixedMotionFrames++;
                        break;
                    case "large_shift":
                        _invalidFrames++;
                        _largeShiftFrames++;
                        break;
                    case "high_residual":
                        _invalidFrames++;
                        _highResidualFrames++;
                        break;
                    default:
                        _invalidFrames++;
                        break;
                }
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _last = null;
                _lastMs = 0;
                ClearCounters();
            }
        }

        /// <summary>
        /// 读取当前累计值，并返回与上一锚点的差、区间时长与帧统计（读取后统计清零）。
        /// timeMs 为该锚点的事件时刻：区间时长必须用它，不能用两次 OCR 观测之间的间隔。
        /// </summary>
        public HudAnchorDelta Next(double accumulatedShiftNorm, long timeMs = 0)
        {
            lock (_gate)
            {
                double? before = _last;
                double? delta = before.HasValue
                    ? accumulatedShiftNorm - before.Value
                    : (double?)null;

                long durationMs = before.HasValue && _lastMs > 0 && timeMs > _lastMs
                    ? timeMs - _lastMs
                    : 0;

                var result = new HudAnchorDelta(
                    before,
                    accumulatedShiftNorm,
                    delta,
                    before.HasValue,
                    _frames,
                    _invalidFrames,
                    _mixedMotionFrames,
                    _largeShiftFrames,
                    _highResidualFrames,
                    _lastMs,
                    timeMs,
                    durationMs);

                _last = accumulatedShiftNorm;
                _lastMs = timeMs;
                ClearCounters();

                return result;
            }
        }

        private void ClearCounters()
        {
            _frames = 0;
            _invalidFrames = 0;
            _mixedMotionFrames = 0;
            _largeShiftFrames = 0;
            _highResidualFrames = 0;
        }
    }
}
