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
        /// 在 ROI 内按运行时尺度缩放模板后匹配（小图标 / 大模板通用）。
        /// 返回值与 <see cref="Find"/> 一致：X/Y 相对 ROI 左上角。
        /// 传入 <paramref name="cache"/> 时复用缩放后的模板，避免每帧重复缩放。
        /// </summary>
        public static MatchResult Find(Mat frame, Mat template, RectangleF? roi,
            double threshold, double scale, ITemplateMatcher matcher,
            ScaledTemplateCache? cache = null)
        {
            if (frame.Empty() || template.Empty()) return new MatchResult();
            if (Math.Abs(scale - 1.0) < 1e-6)
                return Find(frame, template, roi, threshold, matcher);

            if (roi is not RectangleF relative)
                return FindScaled(frame, template, scale, threshold, matcher, cache);

            using Mat? sub = Crop(frame, relative, out _, out _);
            if (sub == null || sub.Empty()) return new MatchResult();

            return FindScaled(sub, template, scale, threshold, matcher, cache);
        }

        /// <summary>
        /// 小图标归一化匹配：把当前帧的 ROI 放大回参考空间（1 / scale），
        /// 用原尺寸模板匹配，再把命中坐标换算回当前帧像素。
        ///
        /// 适用场景：图标很小，直接缩放模板会因重采样损失特征（实测 world_hud
        /// 在 1771×993 下缩放模板只有 0.7911，归一化后为 0.8180）。
        /// 返回值 X/Y 是当前帧像素坐标（已加 ROI 偏移），与 <see cref="Find"/> 不同。
        /// </summary>
        public static MatchResult FindNormalized(Mat frame, Mat template, RectangleF? roi,
            double threshold, double scale, ITemplateMatcher matcher)
        {
            if (frame.Empty() || template.Empty()) return new MatchResult();
            if (scale <= 0) return new MatchResult();

            int offsetX = 0;
            int offsetY = 0;
            Mat? cropped = null;
            Mat search;

            if (roi is RectangleF relative)
            {
                cropped = Crop(frame, relative, out offsetX, out offsetY);
                if (cropped == null || cropped.Empty()) return new MatchResult();
                search = cropped;
            }
            else
            {
                search = frame;
            }

            try
            {
                if (Math.Abs(scale - 1.0) < 1e-6)
                {
                    MatchResult direct = matcher.Find(search, template, threshold);
                    direct.X += offsetX;
                    direct.Y += offsetY;
                    return direct;
                }

                double inverse = 1.0 / scale;
                var size = new OpenCvSharp.Size(
                    Math.Max(1, (int)Math.Round(search.Width * inverse)),
                    Math.Max(1, (int)Math.Round(search.Height * inverse)));

                using var upscaled = new Mat();
                Cv2.Resize(search, upscaled, size, 0, 0, InterpolationFlags.Linear);
                if (template.Width > upscaled.Width || template.Height > upscaled.Height)
                    return new MatchResult();

                MatchResult match = matcher.Find(upscaled, template, threshold);
                match.X = (int)Math.Round(match.X * scale) + offsetX;
                match.Y = (int)Math.Round(match.Y * scale) + offsetY;
                return match;
            }
            finally
            {
                cropped?.Dispose();
            }
        }

        private static MatchResult FindScaled(Mat search, Mat template, double scale,
            double threshold, ITemplateMatcher matcher, ScaledTemplateCache? cache)
        {
            if (cache != null)
                return matcher.Find(search, cache.GetScaled(template, scale), threshold);

            var size = new OpenCvSharp.Size(
                Math.Max(1, (int)Math.Round(template.Width * scale)),
                Math.Max(1, (int)Math.Round(template.Height * scale)));

            using var scaled = new Mat();
            Cv2.Resize(template, scaled, size, 0, 0, InterpolationFlags.Linear);
            return matcher.Find(search, scaled, threshold);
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
