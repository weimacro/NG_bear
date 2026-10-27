using System;
using System.Collections.Generic;
using NG_bear.core.Direction;
using NG_bear.core.Direction.Visual;
using OpenCvSharp;

namespace NG_bear.Tests.Offline
{
    public readonly record struct OfflineFrameResult(
        bool Valid,
        string Reason,
        double ShiftNorm,
        double AccumulatedShiftNorm,
        double? RelativeDeg,
        VisualTurnSegment? ClosedTurn);

    /// <summary>
    /// 离线方向管线：把生产代码里的纯逻辑类按监控循环的顺序装配起来，
    /// 用合成图像序列驱动，不需要游戏、截图或真实时钟。
    ///
    /// 本 harness 与生产监控循环一样，只产出「相对视觉旋转」，
    /// 不构造绝对朝向，也不含地图箭头相关链路。
    ///
    /// 注意：这里没有复制监控循环的线程调度与暂停判定，因此它验证的是
    /// 「算法与状态契约」，不是「监控循环的调度正确性」；后者仍由实机验证。
    /// </summary>
    public sealed class OfflineDirectionHarness : IDisposable
    {
        private readonly VisualMotionEstimator _estimator = new();
        private readonly VisualRotationTracker _tracker;
        private readonly VisualTurnSegmentTracker _turns = new();
        private readonly DirectionCalibrator _calibrator = new();
        private readonly HudAnchorAccumulator _anchor = new();
        private readonly Dictionary<string, int> _reasons = new(StringComparer.Ordinal);
        private readonly List<VisualTurnSegment> _turnList = new();

        private Mat? _mask;
        private OpenCvSharp.Size _maskSize;
        private int _invalidRun;

        public OfflineDirectionHarness(double degreesPerWidthUnit = 0.0)
        {
            _tracker = new VisualRotationTracker();
            if (degreesPerWidthUnit > 0.0) _tracker.SetScale(degreesPerWidthUnit);
        }

        public int ValidFrames { get; private set; }
        public int InvalidFrames { get; private set; }
        public int MaxInvalidRun { get; private set; }
        public int FrameCount { get; private set; }

        public IReadOnlyList<VisualTurnSegment> Turns => _turnList;
        public IReadOnlyDictionary<string, int> Reasons => _reasons;
        public double AccumulatedShiftNorm => _tracker.AccumulatedShiftNorm;

        /// <summary>相对角度。未标定时必须为 null（不得用 0° 冒充）</summary>
        public double? RelativeDegrees => _tracker.IsCalibrated ? _tracker.RelativeDeg : null;

        public int ConsecutiveInvalidFrames => _tracker.ConsecutiveInvalidFrames;
        public bool IsCalibrated => _tracker.IsCalibrated;
        public DirectionCalibrationResult Calibration => _calibrator.Result;

        public OfflineFrameResult PushFrame(Mat previous, Mat current, long timeMs)
        {
            EnsureMask(previous.Size());

            VisualMotionResult motion = _estimator.Estimate(previous, current, _mask!);
            VisualRotationUpdate update = _tracker.Push(timeMs, motion.ToSample(0));

            bool isBaseline = update.Kind == VisualRotationUpdateKind.Baseline;
            bool valid = motion.IsValid && update.Kind is
                VisualRotationUpdateKind.Accepted or
                VisualRotationUpdateKind.Unscaled or
                VisualRotationUpdateKind.Baseline;

            // 与监控循环保持同一口径：
            //   估计本身失败 → 用估计原因；估计成功但被门控/累计器拒绝 → 用状态机原因
            string reason = isBaseline
                ? "baseline"
                : valid
                    ? "ok"
                    : motion.IsValid
                        ? update.Reason
                        : FirstNonEmpty(motion.Reason, update.Reason);

            FrameCount++;
            if (valid)
            {
                ValidFrames++;
                _invalidRun = 0;
            }
            else
            {
                InvalidFrames++;
                _invalidRun++;
                if (_invalidRun > MaxInvalidRun) MaxInvalidRun = _invalidRun;
            }

            _reasons[reason] = _reasons.TryGetValue(reason, out int count) ? count + 1 : 1;
            if (!isBaseline) _anchor.NoteFrame(valid ? "ok" : reason);

            if (update.Kind == VisualRotationUpdateKind.Reset)
            {
                _anchor.Reset();
            }
            else if (!valid)
            {
                _tracker.Relocalize(timeMs);
            }

            VisualTurnSegment? closed = isBaseline
                ? null
                : _turns.Push(timeMs, motion.ShiftNorm, valid);
            if (closed != null) _turnList.Add(closed);

            return new OfflineFrameResult(
                valid, reason, motion.ShiftNorm,
                _tracker.AccumulatedShiftNorm, RelativeDegrees, closed);
        }

        /// <summary>输入静止画面（前后帧相同）。</summary>
        public OfflineFrameResult PushStill(Mat frame, long timeMs)
            => PushFrame(frame, frame, timeMs);

        /// <summary>
        /// 模拟一次已确认的 HUD 标签切换：更新锚点、提交标定样本。
        /// 参数与监控循环保持一致（静止判定、区间帧统计）；
        /// 不再据此构造绝对朝向，标签只作为独立的粗粒度观测。
        /// </summary>
        public CalibrationAttempt OnHudTransition(
            CompassLabel from,
            CompassLabel to,
            long previousCapturedMs,
            long capturedMs,
            int frames,
            bool steadyBefore,
            bool steadyAfter,
            int invalidFrames = 0,
            int mixedMotionFrames = 0,
            int largeShiftFrames = 0,
            int highResidualFrames = 0,
            int intermediateLabels = 0)
        {
            HudAnchorDelta anchor = _anchor.Next(_tracker.AccumulatedShiftNorm, capturedMs);

            var window = new CalibrationWindow
            {
                From = from,
                To = to,
                IntermediateLabelChanges = intermediateLabels,
                ShiftBefore = anchor.Before,
                ShiftAfter = anchor.After,
                Frames = frames,
                InvalidFrames = invalidFrames,
                MixedMotionFrames = mixedMotionFrames,
                LargeShiftFrames = largeShiftFrames,
                HighResidualFrames = highResidualFrames,
                // 与监控循环一致：区间时长取两次锚点事件之间，而不是两次观测之间
                DurationMs = anchor.DurationMs,
                SteadyBefore = steadyBefore,
                SteadyAfter = steadyAfter,
                ObservedAtMs = capturedMs
            };

            CalibrationAttempt attempt = _calibrator.TryAdd(window);
            if (_calibrator.Result.IsCalibrated)
                _tracker.SetScale(_calibrator.Result.DegreesPerWidthUnit);

            return attempt;
        }

        /// <summary>结束当前转向段（等价于监控循环的停止/暂停收尾）。</summary>
        public VisualTurnSegment? FlushTurns(long timeMs, string reason = "stopped")
        {
            VisualTurnSegment? closed = _turns.Flush(timeMs, reason);
            if (closed != null) _turnList.Add(closed);
            return closed;
        }

        private void EnsureMask(OpenCvSharp.Size size)
        {
            if (_mask != null && _maskSize == size) return;

            _mask?.Dispose();
            _mask = VisualMotionEstimator.CreateMask(size, Array.Empty<System.Drawing.Rectangle>());
            _maskSize = size;
        }

        private static string FirstNonEmpty(string first, string second)
            => !string.IsNullOrEmpty(first) ? first : second;

        public void Dispose()
        {
            _mask?.Dispose();
            _mask = null;
        }
    }
}
