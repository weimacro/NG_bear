using NG_bear.core.Recognition;
using OpenCvSharp;
using System;

namespace NG_bear.core.Scripting
{
    /// <summary>
    /// 脚本用的视觉原语：像素占比统计 + ROI 模板匹配。
    ///
    /// 只做「一帧上的纯计算」，不取帧、不 sleep、不判超时——那些属于执行器。
    /// 颜色范围与钓鱼识别保持一致，保证脚本判定与内置功能看到的是同一套标准。
    /// </summary>
    public static class ScriptVision
    {
        private static readonly Scalar WhiteLow = new(200, 200, 200);
        private static readonly Scalar WhiteHigh = new(255, 255, 255);

        // 白色气泡 + 浅蓝水花（OpenCV 是 BGR 顺序）
        private static readonly Scalar LightBlueLow = new(190, 170, 140);
        private static readonly Scalar LightBlueHigh = new(255, 255, 235);

        // 强红（红竿 / 红色提示），与 FishingController 的 RedLow / RedHigh 一致
        private static readonly Scalar RedLow = new(0, 0, 140);
        private static readonly Scalar RedHigh = new(110, 110, 255);

        private static readonly Scalar GreenLow = new(0, 140, 0);
        private static readonly Scalar GreenHigh = new(110, 255, 110);

        /// <summary>
        /// 统计 ROI 内命中某颜色的像素占比（0~1）。区域为空或颜色未知时返回 0。
        /// </summary>
        public static double MeasureRatio(Mat frame, ScriptRoi roi, string color)
        {
            if (frame == null || frame.Empty()) return 0;
            if (!TryGetBounds(color, out Scalar low, out Scalar high)) return 0;

            using Mat? crop = Vision.RoiMatcher.Crop(frame, roi.ToRectangleF(), out _, out _);
            if (crop == null || crop.Empty()) return 0;

            using var mask = new Mat();
            Cv2.InRange(crop, low, high, mask);

            int total = crop.Rows * crop.Cols;
            if (total <= 0) return 0;

            return (double)Cv2.CountNonZero(mask) / total;
        }

        /// <summary>在 ROI 内做一次模板匹配；返回是否达到阈值。</summary>
        public static bool Match(Mat frame, Mat template, ScriptRoi roi, double threshold,
            ITemplateMatcher matcher, out MatchResult result)
        {
            result = new MatchResult();
            if (frame == null || frame.Empty() || template == null || template.Empty()) return false;

            result = Vision.RoiMatcher.Find(frame, template, roi.ToRectangleF(), threshold, matcher);
            return result.IsFound && result.Confidence >= threshold;
        }

        /// <summary>比较符求值（脚本里统一用字符串表达）。</summary>
        public static bool Compare(double left, string op, double right) => op switch
        {
            "gt" => left > right,
            "gte" => left >= right,
            "lt" => left < right,
            "lte" => left <= right,
            _ => false,
        };

        private static bool TryGetBounds(string color, out Scalar low, out Scalar high)
        {
            switch (color)
            {
                case "white":
                    low = WhiteLow;
                    high = WhiteHigh;
                    return true;
                case "lightblue":
                    low = LightBlueLow;
                    high = LightBlueHigh;
                    return true;
                case "red":
                    low = RedLow;
                    high = RedHigh;
                    return true;
                case "green":
                    low = GreenLow;
                    high = GreenHigh;
                    return true;
                default:
                    low = default;
                    high = default;
                    return false;
            }
        }
    }
}
