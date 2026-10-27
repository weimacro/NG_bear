using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Drawing;

namespace NG_bear.core.Direction.Visual
{
    /// <summary>单帧视觉估计结果（处理分辨率坐标）。</summary>
    public sealed class VisualMotionResult
    {
        public bool IsValid { get; init; }
        public string Reason { get; init; } = "";
        public int FeatureCount { get; init; }
        public int MatchedCount { get; init; }
        public int InlierCount { get; init; }
        public double ShiftNorm { get; init; }
        public double ShiftPx { get; init; }

        /// <summary>内点相对中位数的平均偏差（x、y 各取绝对值后相加，单位像素）</summary>
        public double ResidualPx { get; init; }

        /// <summary>
        /// 水平位移的稳健离散度（全部匹配点的 IQR，像素）。
        /// 配合 OppositeRatio 使用：仅凭离散度无法区分「视差」和「多股运动」。
        /// </summary>
        public double SpreadPx { get; init; }

        /// <summary>垂直位移中位数（像素）。旋转时通常接近 0，可用于排除上下俯仰</summary>
        public double MedianDyPx { get; init; }

        /// <summary>
        /// 与中位数位移「方向相反」的匹配点比例（0~1）。
        /// 前后景视差只会改变位移大小，不会让方向相反；比例偏高说明画面里确有另一股运动。
        /// 中位数位移本身接近 0（静止）时该值含义不清，固定为 0。
        /// </summary>
        public double OppositeRatio { get; init; }

        /// <summary>左半 / 右半画面各自的中位数水平位移（像素）</summary>
        public double LeftShiftPx { get; init; }
        public double RightShiftPx { get; init; }

        /// <summary>特征检测用的第几轮（1=正常参数，2=补充参数）</summary>
        public int FeaturePass { get; init; } = 1;

        public long FlowMs { get; init; }

        public double InlierRatio => MatchedCount > 0 ? (double)InlierCount / MatchedCount : 0.0;

        /// <summary>
        /// 转成门控输入。集中在这里转换，避免调用方把三个计数按错顺序传参。
        /// 计数一律夹到非负，间隔由调用方按实际帧时间填写。
        /// </summary>
        public VisualMotionSample ToSample(long gapMs)
            => new(
                Math.Max(0, FeatureCount),
                Math.Max(0, MatchedCount),
                Math.Max(0, InlierCount),
                ResidualPx,
                ShiftNorm,
                gapMs,
                Math.Max(0.0, SpreadPx),
                Math.Clamp(OppositeRatio, 0.0, 1.0));
    }

    /// <summary>
    /// 帧间位移估计：稀疏 Lucas-Kanade 光流 + 稳健中位数。
    ///
    /// 为什么用「位移」而不是相似变换的旋转分量：
    ///   第一人称镜头绕竖直轴（yaw）转动时，画面内容主要表现为水平平移，
    ///   而不是图像平面旋转。用相似变换的旋转项会把 yaw 当成 0°，是错误模型。
    ///   因此这里估计内容位移，再由 VisualAngleConverter 换算成角度（未标定时不换算）。
    ///
    /// 只处理已经缩放、灰度化并带掩码的帧；本类不截图、不读配置、不写日志。
    /// </summary>
    public sealed class VisualMotionEstimator
    {
        public VisualMotionResult Estimate(Mat previousGray, Mat currentGray, Mat mask)
        {
            long start = DirectionClock.NowMs;

            if (previousGray == null || currentGray == null ||
                previousGray.Empty() || currentGray.Empty() ||
                previousGray.Size() != currentGray.Size())
            {
                return new VisualMotionResult
                {
                    Reason = "frame_size_mismatch",
                    FlowMs = DirectionClock.NowMs - start
                };
            }

            Point2f[] features = DetectFeatures(
                previousGray, mask,
                DirectionSettings.VisualQualityLevel,
                DirectionSettings.VisualMinDistancePx,
                out int featurePass);

            // 特征补充：只在角点不足时用更低的检测门槛再试一次。
            // 注意这不改变 VisualMinFeatures 的验收门槛，只是让「画面偏暗/纹理少」时还有机会拿到点。
            if (features.Length < DirectionSettings.VisualMinFeatures)
            {
                Point2f[] fallback = DetectFeatures(
                    previousGray, mask,
                    DirectionSettings.VisualFallbackQualityLevel,
                    DirectionSettings.VisualFallbackMinDistancePx,
                    out _);

                if (fallback.Length > features.Length)
                {
                    features = fallback;
                    featurePass = 2;
                }
            }

            if (features.Length == 0)
            {
                return new VisualMotionResult
                {
                    Reason = "few_features",
                    FeaturePass = featurePass,
                    FlowMs = DirectionClock.NowMs - start
                };
            }

            using InputArray previousPoints = InputArray.Create(features);
            using var nextPointsMat = new Mat();
            using var statusMat = new Mat();
            using var errorMat = new Mat();

            Cv2.CalcOpticalFlowPyrLK(
                previousGray,
                currentGray,
                previousPoints,
                nextPointsMat,
                statusMat,
                errorMat,
                new OpenCvSharp.Size(DirectionSettings.VisualLkWinSize, DirectionSettings.VisualLkWinSize),
                DirectionSettings.VisualLkMaxLevel);

            nextPointsMat.GetArray(out Point2f[] nextPoints);
            statusMat.GetArray(out byte[] status);
            errorMat.GetArray(out float[] errors);

            if (nextPoints.Length < features.Length || status.Length < features.Length)
            {
                return new VisualMotionResult
                {
                    Reason = "flow_output_mismatch",
                    FeatureCount = features.Length,
                    FeaturePass = featurePass,
                    FlowMs = DirectionClock.NowMs - start
                };
            }

            var xs = new List<double>(features.Length);
            var dx = new List<double>(features.Length);
            var dy = new List<double>(features.Length);

            for (int i = 0; i < features.Length; i++)
            {
                if (status[i] == 0) continue;
                if (errors[i] > DirectionSettings.VisualMaxLkError) continue;

                xs.Add(features[i].X);
                dx.Add(nextPoints[i].X - features[i].X);
                dy.Add(nextPoints[i].Y - features[i].Y);
            }

            if (dx.Count == 0)
            {
                return new VisualMotionResult
                {
                    Reason = "no_match",
                    FeatureCount = features.Length,
                    FeaturePass = featurePass,
                    FlowMs = DirectionClock.NowMs - start
                };
            }

            double medianX = Median(dx);
            double medianY = Median(dy);

            // 用 MAD（中位数绝对偏差）做稳健外点剔除：两帧之间新出现/消失的物体会给出孤立的大位移。
            // x、y 分别计算容差：垂直方向的抖动不应放宽水平方向的判据。
            double madX = MedianAbsoluteDeviation(dx, medianX);
            double madY = MedianAbsoluteDeviation(dy, medianY);
            double toleranceX = Math.Max(1.5, 3.0 * madX);
            double toleranceY = Math.Max(1.5, 3.0 * madY);

            var inlierDx = new List<double>(dx.Count);
            var inlierDy = new List<double>(dx.Count);

            for (int i = 0; i < dx.Count; i++)
            {
                if (Math.Abs(dx[i] - medianX) > toleranceX) continue;
                if (Math.Abs(dy[i] - medianY) > toleranceY) continue;

                inlierDx.Add(dx[i]);
                inlierDy.Add(dy[i]);
            }

            if (inlierDx.Count == 0)
            {
                return new VisualMotionResult
                {
                    Reason = "no_inlier",
                    FeatureCount = features.Length,
                    MatchedCount = dx.Count,
                    FeaturePass = featurePass,
                    FlowMs = DirectionClock.NowMs - start
                };
            }

            // 最终位移用内点的中位数，残差也相对它计算，避免被外点带偏
            double finalX = Median(inlierDx);
            double finalY = Median(inlierDy);

            double residualSum = 0.0;
            for (int i = 0; i < inlierDx.Count; i++)
                residualSum += Math.Abs(inlierDx[i] - finalX) + Math.Abs(inlierDy[i] - finalY);

            // 左右半画面的中位数位移必须用「全部匹配点」计算，而不是只算全局内点：
            // 当画面里存在两股相反运动时，全局 MAD 可能接近 0，少数一侧会被当作外点剔除，
            // 只用内点会得出「两侧位移相同」的错误结论。这里分开算才是独立证据。
            int half = previousGray.Width / 2;
            var leftDx = new List<double>();
            var rightDx = new List<double>();
            for (int i = 0; i < xs.Count; i++)
            {
                if (xs[i] < half) leftDx.Add(dx[i]);
                else rightDx.Add(dx[i]);
            }

            int processWidth = previousGray.Width;
            return new VisualMotionResult
            {
                IsValid = true,
                Reason = "ok",
                FeatureCount = features.Length,
                MatchedCount = dx.Count,
                InlierCount = inlierDx.Count,
                ShiftPx = finalX,
                ShiftNorm = processWidth > 0 ? finalX / processWidth : 0.0,
                ResidualPx = residualSum / inlierDx.Count,
                // 离散度用「全部匹配点」的水平 IQR（75% - 25%）。
                // 不用 MAD：当画面里两股相反运动接近各占一半时，MAD 会算成 0，
                // 看起来比真实情况「更一致」，正好掩盖了多股运动。
                SpreadPx = InterquartileRange(dx),
                OppositeRatio = ComputeOppositeRatio(dx, finalX),
                MedianDyPx = finalY,
                LeftShiftPx = leftDx.Count > 0 ? Median(leftDx) : finalX,
                RightShiftPx = rightDx.Count > 0 ? Median(rightDx) : finalX,
                FeaturePass = featurePass,
                FlowMs = DirectionClock.NowMs - start
            };
        }

        /// <summary>角点检测：参数显式传入，便于第二轮用更低的门槛补充特征。</summary>
        private static Point2f[] DetectFeatures(
            Mat gray, Mat mask, double qualityLevel, int minDistance, out int pass)
        {
            pass = qualityLevel >= DirectionSettings.VisualQualityLevel ? 1 : 2;

            return Cv2.GoodFeaturesToTrack(
                gray,
                DirectionSettings.VisualMaxCorners,
                qualityLevel,
                minDistance,
                mask,
                blockSize: 3,
                useHarrisDetector: false,
                k: 0.04);
        }

        /// <summary>把排除矩形涂黑到掩码上（白色=参与光流）。矩形使用处理分辨率坐标。</summary>
        public static Mat CreateMask(OpenCvSharp.Size size, IEnumerable<Rectangle> excluded)
        {
            var mask = new Mat(size, MatType.CV_8UC1, Scalar.All(255));
            foreach (Rectangle rect in excluded)
            {
                var clipped = Rectangle.Intersect(rect, new Rectangle(0, 0, size.Width, size.Height));
                if (clipped.Width <= 0 || clipped.Height <= 0) continue;

                Cv2.Rectangle(mask,
                    new OpenCvSharp.Rect(clipped.X, clipped.Y, clipped.Width, clipped.Height),
                    Scalar.All(0), -1);
            }

            return mask;
        }

        /// <summary>
        /// 与中位数方向相反、且幅度不可忽略的匹配点占比。
        /// 中位数接近 0 时方向本身没有意义，返回 0（交给静止阈值处理）。
        /// </summary>
        private static double ComputeOppositeRatio(List<double> dx, double medianX)
        {
            if (dx.Count == 0) return 0.0;
            if (Math.Abs(medianX) < DirectionSettings.VisualOppositeMinShiftPx) return 0.0;

            int opposite = 0;
            foreach (double value in dx)
            {
                if (value * medianX < 0 &&
                    Math.Abs(value) >= DirectionSettings.VisualOppositeMinShiftPx)
                {
                    opposite++;
                }
            }

            return (double)opposite / dx.Count;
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

        private static double Percentile(List<double> values, double percentile)
        {
            if (values.Count == 0) return 0.0;

            var sorted = new List<double>(values);
            sorted.Sort();
            int index = (int)Math.Ceiling(percentile * sorted.Count) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
        }

        private static double InterquartileRange(List<double> values)
            => Percentile(values, 0.75) - Percentile(values, 0.25);

        private static double MedianAbsoluteDeviation(List<double> values, double median)
        {
            var deviations = new List<double>(values.Count);
            foreach (double value in values)
                deviations.Add(Math.Abs(value - median));

            return Median(deviations);
        }
    }
}
