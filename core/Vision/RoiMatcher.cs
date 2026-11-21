using NG_bear.core.Recognition;
using OpenCvSharp;
using System;
using System.Drawing;
using Rect = OpenCvSharp.Rect;

namespace NG_bear.core.Vision
{
    /// <summary>
    /// 按比例 ROI 取模板匹配：全项目统一在这里做「比例 → 像素 → 裁剪 → 匹配」，
    /// 不再每个识别器各写一遍 clamps 与 new Mat(frame, rect)。
    /// </summary>
    public static class RoiMatcher
    {
        /// <summary>
        /// 在 ROI（相对客户区比例，null = 全帧）里匹配模板，返回该 ROI 的匹配结果
        /// （MatchResult.X/Y 相对 ROI 左上角）。
        /// </summary>
        public static MatchResult Find(Mat frame, Mat template, RectangleF? roi,
            double threshold, ITemplateMatcher matcher)
        {
            if (frame.Empty() || template.Empty()) return new MatchResult();
            if (roi is not RectangleF relative) return matcher.Find(frame, template, threshold);

            using Mat? sub = Crop(frame, relative, out _, out _);
            if (sub == null || sub.Empty()) return new MatchResult();

            return matcher.Find(sub, template, threshold);
        }

        /// <summary>
        /// 按比例裁出 ROI 视图（调用方负责 Dispose）；offset 是该 ROI 在整帧里的像素原点。
        /// 比例非法或区域过小时返回 null。
        /// </summary>
        public static Mat? Crop(Mat frame, RectangleF roi, out int offsetX, out int offsetY)
        {
            offsetX = 0;
            offsetY = 0;
            if (frame.Empty()) return null;

            int x = Math.Clamp((int)(frame.Width * roi.X), 0, frame.Width);
            int y = Math.Clamp((int)(frame.Height * roi.Y), 0, frame.Height);
            int width = Math.Clamp((int)(frame.Width * roi.Width), 0, frame.Width - x);
            int height = Math.Clamp((int)(frame.Height * roi.Height), 0, frame.Height - y);
            if (width <= 0 || height <= 0) return null;

            offsetX = x;
            offsetY = y;
            return new Mat(frame, new Rect(x, y, width, height));
        }

        /// <summary>
        /// 按像素矩形裁出视图（用于「上次命中位置 ± 余量」的局部搜索）；
        /// offset 是该矩形在整帧里的像素原点，调用方负责 Dispose。
        /// </summary>
        public static Mat? CropPixels(Mat frame, Rectangle roi, out int offsetX, out int offsetY)
        {
            offsetX = 0;
            offsetY = 0;
            if (frame.Empty()) return null;

            int x = Math.Clamp(roi.X, 0, frame.Width);
            int y = Math.Clamp(roi.Y, 0, frame.Height);
            int width = Math.Clamp(roi.Width, 0, frame.Width - x);
            int height = Math.Clamp(roi.Height, 0, frame.Height - y);
            if (width <= 0 || height <= 0) return null;

            offsetX = x;
            offsetY = y;
            return new Mat(frame, new Rect(x, y, width, height));
        }
    }
}
