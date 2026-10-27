using System;
using System.Collections.Generic;

namespace NG_bear.core.Direction.Visual
{
    /// <summary>1 秒窗口的视觉性能与拒绝原因汇总。</summary>
    public sealed class VisualPerfSnapshot
    {
        public int Frames { get; init; }
        public int ValidFrames { get; init; }
        public int InvalidFrames { get; init; }

        /// <summary>本窗口内最长连续无效帧数（用来发现「连续 15 次无效」这类时段）</summary>
        public int MaxInvalidRun { get; init; }

        public double AvgCaptureMs { get; init; }
        public double P95CaptureMs { get; init; }
        public double AvgFlowMs { get; init; }
        public double P95FlowMs { get; init; }
        public double MedianShiftNorm { get; init; }

        /// <summary>有效帧的平均残差 / 水平离散度（像素）</summary>
        public double AvgResidualValid { get; init; }
        public double AvgSpreadValid { get; init; }

        /// <summary>无效帧的平均残差 / 水平离散度（像素）：用于判断 high_residual 是噪声还是多股运动</summary>
        public double AvgResidualInvalid { get; init; }
        public double AvgSpreadInvalid { get; init; }

        /// <summary>无效帧中左右半画面各自的中位数位移均值：两侧差异大说明不是单纯旋转</summary>
        public double AvgInvalidLeftShift { get; init; }
        public double AvgInvalidRightShift { get; init; }

        /// <summary>本窗口各拒绝原因的帧数（不是日志行数）</summary>
        public IReadOnlyDictionary<string, int> ReasonCounts { get; init; }
            = new Dictionary<string, int>();

        public bool IsEmpty => Frames == 0;
    }

    /// <summary>
    /// 视觉循环的性能聚合（纯逻辑）。
    ///
    /// 关键：拒绝原因按「帧」计数，而不是按「日志行」计数。
    /// 之前 vis_invalid 日志被 1 秒节流，导致用户看到的 high_residual=23 其实是日志行数，
    /// 无法据此判断 160 个无效帧到底有多少是残差超限。这里补齐真实分布。
    /// </summary>
    public sealed class VisualPerfWindow
    {
        private readonly List<double> _captureMs = new();
        private readonly List<double> _flowMs = new();
        private readonly List<double> _shiftNorm = new();
        private readonly Dictionary<string, int> _reasonCounts = new(StringComparer.Ordinal);

        private int _frames;
        private int _validFrames;
        private int _invalidFrames;
        private int _invalidRun;
        private int _maxInvalidRun;

        private double _residualValidSum;
        private double _spreadValidSum;
        private double _residualInvalidSum;
        private double _spreadInvalidSum;
        private double _invalidLeftSum;
        private double _invalidRightSum;

        public int Frames => _frames;

        public void Add(double captureMs, in VisualMotionResult motion, bool valid, string reason)
        {
            _frames++;
            if (valid)
            {
                _validFrames++;
                _invalidRun = 0;

                _residualValidSum += Math.Max(0.0, motion.ResidualPx);
                _spreadValidSum += Math.Max(0.0, motion.SpreadPx);
            }
            else
            {
                _invalidFrames++;
                _invalidRun++;
                if (_invalidRun > _maxInvalidRun) _maxInvalidRun = _invalidRun;

                _residualInvalidSum += Math.Max(0.0, motion.ResidualPx);
                _spreadInvalidSum += Math.Max(0.0, motion.SpreadPx);
                _invalidLeftSum += motion.LeftShiftPx;
                _invalidRightSum += motion.RightShiftPx;
            }

            string key = string.IsNullOrEmpty(reason) ? "unknown" : reason;
            _reasonCounts[key] = _reasonCounts.TryGetValue(key, out int count) ? count + 1 : 1;

            _captureMs.Add(Math.Max(0.0, captureMs));
            _flowMs.Add(Math.Max(0.0, motion.FlowMs));
            _shiftNorm.Add(motion.ShiftNorm);
        }

        public VisualPerfSnapshot Flush()
        {
            var snapshot = new VisualPerfSnapshot
            {
                Frames = _frames,
                ValidFrames = _validFrames,
                InvalidFrames = _invalidFrames,
                MaxInvalidRun = _maxInvalidRun,
                AvgCaptureMs = Average(_captureMs),
                P95CaptureMs = Percentile(_captureMs, 0.95),
                AvgFlowMs = Average(_flowMs),
                P95FlowMs = Percentile(_flowMs, 0.95),
                MedianShiftNorm = Median(_shiftNorm),
                AvgResidualValid = _validFrames > 0 ? _residualValidSum / _validFrames : 0.0,
                AvgSpreadValid = _validFrames > 0 ? _spreadValidSum / _validFrames : 0.0,
                AvgResidualInvalid = _invalidFrames > 0 ? _residualInvalidSum / _invalidFrames : 0.0,
                AvgSpreadInvalid = _invalidFrames > 0 ? _spreadInvalidSum / _invalidFrames : 0.0,
                AvgInvalidLeftShift = _invalidFrames > 0 ? _invalidLeftSum / _invalidFrames : 0.0,
                AvgInvalidRightShift = _invalidFrames > 0 ? _invalidRightSum / _invalidFrames : 0.0,
                ReasonCounts = new Dictionary<string, int>(_reasonCounts, StringComparer.Ordinal)
            };

            _frames = 0;
            _validFrames = 0;
            _invalidFrames = 0;
            _invalidRun = 0;
            _maxInvalidRun = 0;
            _residualValidSum = 0.0;
            _spreadValidSum = 0.0;
            _residualInvalidSum = 0.0;
            _spreadInvalidSum = 0.0;
            _invalidLeftSum = 0.0;
            _invalidRightSum = 0.0;
            _reasonCounts.Clear();
            _captureMs.Clear();
            _flowMs.Clear();
            _shiftNorm.Clear();

            return snapshot;
        }

        private static double Average(List<double> values)
        {
            if (values.Count == 0) return 0.0;
            double sum = 0.0;
            foreach (double value in values) sum += value;
            return sum / values.Count;
        }

        private static double Percentile(List<double> values, double percentile)
        {
            if (values.Count == 0) return 0.0;

            var sorted = new List<double>(values);
            sorted.Sort();
            int index = (int)Math.Ceiling(percentile * sorted.Count) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
        }

        private static double Median(List<double> values)
        {
            if (values.Count == 0) return 0.0;

            var sorted = new List<double>(values);
            sorted.Sort();
            int middle = sorted.Count / 2;
            return sorted.Count % 2 == 1
                ? sorted[middle]
                : (sorted[middle - 1] + sorted[middle]) / 2.0;
        }
    }
}
