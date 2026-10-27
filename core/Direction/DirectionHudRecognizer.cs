using NG_bear.core.Capture;
using NG_bear.core.Recognition;
using NG_bear.core.Window;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace NG_bear.core.Direction
{
    /// <summary>
    /// 方向 HUD 识别器。
    ///
    /// 输入：游戏客户区右上角的一条窄带截图（独立 ROI，不依赖坐标 OCR 的裁剪结果）。
    /// 输出：方向标签、OCR 置信度、截图/识别时刻、标签包围盒、失败原因。
    ///
    /// 流程：
    ///   1. 直接用 IScreenCapture.CaptureRegion 截取 ROI（该方法每次都是新画面，不走 100ms 缓存）；
    ///   2. 用红色阈值 + 连通域找到红色方向标签（现有坐标 OCR 用「白字黑边」掩码，
    ///      会随机把红色标签裁掉，所以这里必须独立定位）；
    ///   3. 只把标签附近的小块交给现有 IOcrEngine.RecognizeLine，复用已加载的 OCR 模型；
    ///   4. 校验 OCR 文本只能命中一个方向字，多个方向字视为不可信。
    ///
    /// 本类不判断标签切换，切换确认由 HudLabelStabilizer 完成。
    /// </summary>
    public sealed class DirectionHudRecognizer
    {
        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _screenCapture;
        private readonly IOcrEngine _ocrEngine;

        private long _lastDumpMs = long.MinValue / 2;
        private readonly HashSet<CompassLabel> _dumpedLabels = new();

        public DirectionHudRecognizer(
            IWindowManager windowManager,
            IScreenCapture screenCapture,
            IOcrEngine ocrEngine)
        {
            _windowManager = windowManager;
            _screenCapture = screenCapture;
            _ocrEngine = ocrEngine;
        }

        /// <summary>
        /// OCR 预热：只加载单行识别模型，不截图、不依赖游戏窗口。
        /// 返回耗时（毫秒），由调用方写入 hud_warmup 日志。
        /// 必须在后台线程调用，否则会卡住 UI。
        /// </summary>
        public long WarmUp()
        {
            long start = DirectionClock.NowMs;
            _ocrEngine.WarmUpLine();
            return DirectionClock.NowMs - start;
        }

        public HudDirectionObservation Recognize()
        {
            long capturedAtMs = DirectionClock.NowMs;

            IntPtr hwnd = _windowManager.FindWindow(GameProfile.ProcessName);
            if (hwnd == IntPtr.Zero)
                return HudDirectionObservation.Fail("window_not_found", capturedAtMs, DirectionClock.NowMs);

            if (_windowManager.IsWindowMinimized(hwnd))
                return HudDirectionObservation.Fail("window_minimized", capturedAtMs, DirectionClock.NowMs);

            // 快速路径直接从屏幕拷贝，必须保证游戏在前台、没有被其它窗口遮住
            if (!_windowManager.IsForeground(hwnd))
                return HudDirectionObservation.Fail("not_foreground", capturedAtMs, DirectionClock.NowMs);

            Rectangle client = _windowManager.GetClientScreenRect(hwnd);
            if (client.Width <= 0 || client.Height <= 0)
                return HudDirectionObservation.Fail("client_rect_empty", capturedAtMs, DirectionClock.NowMs);

            Rectangle roi = ComputeRoi(client);
            if (roi.Width <= 0 || roi.Height <= 0)
                return HudDirectionObservation.Fail("roi_empty", capturedAtMs, DirectionClock.NowMs, roi);

            long captureStart = DirectionClock.NowMs;
            using Mat image = _screenCapture.CaptureRegion(hwnd, roi);
            long captureMs = DirectionClock.NowMs - captureStart;
            long captured = DirectionClock.NowMs;

            if (image == null || image.Empty())
                return HudDirectionObservation.Fail(
                    "capture_empty", captured, DirectionClock.NowMs, roi, captureMs);

            using Mat mask = CreateRedMask(image);
            Rectangle labelBox = FindLabelBox(mask);
            if (labelBox.Width <= 0 || labelBox.Height <= 0)
            {
                TryDumpDebug(image, mask, default(OpenCvSharp.Rect), "no_red_label");
                return HudDirectionObservation.Fail(
                    "no_red_label", captured, DirectionClock.NowMs, roi, captureMs);
            }

            OpenCvSharp.Rect cropRect = PadAndClamp(
                labelBox, new OpenCvSharp.Size(image.Width, image.Height),
                DirectionSettings.LabelCropPadding);

            if (cropRect.Width <= 0 || cropRect.Height <= 0)
            {
                TryDumpDebug(image, mask, cropRect, "crop_empty");
                return HudDirectionObservation.Fail(
                    "crop_empty", captured, DirectionClock.NowMs, roi, captureMs);
            }

            long ocrStart = DirectionClock.NowMs;
            OcrResult ocr;
            try
            {
                using Mat view = new(image, cropRect);
                using Mat crop = view.Clone();
                ocr = _ocrEngine.RecognizeLine(crop);
            }
            catch (Exception ex)
            {
                TryDumpDebug(image, mask, cropRect, "ocr_exception:" + ex.GetType().Name);
                return HudDirectionObservation.Fail(
                    "ocr_exception", captured, DirectionClock.NowMs, roi, captureMs,
                    ocrMs: DirectionClock.NowMs - ocrStart);
            }

            long ocrMs = DirectionClock.NowMs - ocrStart;
            string rawText = string.Concat(ocr.Blocks.Select(b => b.Text)).Trim();

            // 这里是 PaddleLineRecognizer 透传的真实识别分数，不是「识别成功」标记；
            // 成功与否由 IsFound 表示。日志按四位小数输出，避免 0.9996 被舍入成 1。
            float confidence = ocr.Blocks.Count > 0 ? ocr.Blocks.Max(b => b.Confidence) : 0f;

            CompassLabel label = ParseLabel(rawText);
            var bounds = new Rectangle(
                roi.X + labelBox.X, roi.Y + labelBox.Y, labelBox.Width, labelBox.Height);

            if (label == CompassLabel.Unknown)
            {
                TryDumpDebug(image, mask, cropRect, "ocr_no_label raw=" + rawText);
                return HudDirectionObservation.Fail(
                    "ocr_no_label", captured, DirectionClock.NowMs, roi, captureMs, ocrMs,
                    rawText, confidence);
            }

            if (confidence < DirectionSettings.MinHudOcrConfidence)
            {
                TryDumpDebug(image, mask, cropRect, "low_confidence raw=" + rawText);
                return HudDirectionObservation.Fail(
                    "low_confidence", captured, DirectionClock.NowMs, roi, captureMs, ocrMs,
                    rawText, confidence);
            }

            // 每个方向第一次识别成功时落盘一次，便于实机核对四种标签的颜色和位置
            if (DirectionSettings.EnableDebugDump && _dumpedLabels.Add(label))
                TryDumpDebug(image, mask, cropRect, "ok label=" + label, force: true);

            return new HudDirectionObservation
            {
                IsFound = true,
                Label = label,
                Confidence = confidence,
                RawText = rawText,
                CapturedAtMs = captured,
                ObservedAtMs = DirectionClock.NowMs,
                LabelBounds = bounds,
                RoiBounds = roi,
                CaptureMs = captureMs,
                OcrMs = ocrMs
            };
        }

        /// <summary>按客户区比例计算方向 HUD 的独立 ROI（客户区坐标，左上角为原点）。</summary>
        private static Rectangle ComputeRoi(Rectangle client)
        {
            int x = (int)Math.Round(client.Width * DirectionSettings.HudRoiLeftRatio);
            int right = (int)Math.Round(client.Width * DirectionSettings.HudRoiRightRatio);

            int width = Math.Max(0, right - x);
            int height = Math.Min(
                client.Height,
                Math.Max(DirectionSettings.HudRoiMinHeight,
                    (int)Math.Round(client.Height * DirectionSettings.HudRoiBottomRatio)));

            return new Rectangle(x, 0, width, height);
        }

        /// <summary>
        /// 生成红色掩码。BGR 三通道分别判断：R 足够亮、R-G 足够大、R-B 足够大。
        /// 之后做小核膨胀，把汉字断开的笔画连成一个连通域。
        /// </summary>
        private static Mat CreateRedMask(Mat image)
        {
            Mat bgr = image;
            Mat? converted = null;

            if (image.Channels() == 4)
            {
                converted = new Mat();
                Cv2.CvtColor(image, converted, ColorConversionCodes.BGRA2BGR);
                bgr = converted;
            }

            Mat[] channels = bgr.Split();
            try
            {
                using var maskR = new Mat();
                using var rg = new Mat();
                using var rb = new Mat();
                using var maskRG = new Mat();
                using var maskRB = new Mat();

                Cv2.Threshold(channels[2], maskR,
                    DirectionSettings.RedMinValue, 255, ThresholdTypes.Binary);
                Cv2.Subtract(channels[2], channels[1], rg);
                Cv2.Subtract(channels[2], channels[0], rb);
                Cv2.Threshold(rg, maskRG,
                    DirectionSettings.RedMinDeltaRG, 255, ThresholdTypes.Binary);
                Cv2.Threshold(rb, maskRB,
                    DirectionSettings.RedMinDeltaRB, 255, ThresholdTypes.Binary);

                var mask = new Mat();
                Cv2.BitwiseAnd(maskR, maskRG, mask);
                Cv2.BitwiseAnd(mask, maskRB, mask);

                int kernelSize = DirectionSettings.LabelMaskDilateSize;
                if (kernelSize > 1)
                {
                    using var kernel = Cv2.GetStructuringElement(
                        MorphShapes.Rect, new OpenCvSharp.Size(kernelSize, kernelSize));
                    Cv2.Dilate(mask, mask, kernel);
                }

                return mask;
            }
            finally
            {
                foreach (Mat channel in channels) channel.Dispose();
                converted?.Dispose();
            }
        }

        /// <summary>
        /// 在红色掩码中找方向标签：
        ///   - 尺寸过滤排除上方三角；
        ///   - 相邻且近乎相连的候选框合并，防止汉字笔画被拆成多个连通域；
        ///   - 取面积最大的候选。
        /// </summary>
        private static Rectangle FindLabelBox(Mat mask)
        {
            Cv2.FindContours(mask, out OpenCvSharp.Point[][] contours, out _,
                RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            var candidates = new List<Rectangle>();
            foreach (OpenCvSharp.Point[] contour in contours)
            {
                OpenCvSharp.Rect rect = Cv2.BoundingRect(contour);
                if (rect.Width < DirectionSettings.LabelMinWidth ||
                    rect.Width > DirectionSettings.LabelMaxWidth ||
                    rect.Height < DirectionSettings.LabelMinHeight ||
                    rect.Height > DirectionSettings.LabelMaxHeight)
                {
                    continue;
                }

                candidates.Add(new Rectangle(rect.X, rect.Y, rect.Width, rect.Height));
            }

            if (candidates.Count == 0) return Rectangle.Empty;

            // 合并同一汉字的断裂笔画
            bool merged;
            do
            {
                merged = false;
                for (int i = 0; i < candidates.Count && !merged; i++)
                {
                    for (int j = i + 1; j < candidates.Count; j++)
                    {
                        if (!ShouldMerge(candidates[i], candidates[j])) continue;

                        candidates[i] = Rectangle.Union(candidates[i], candidates[j]);
                        candidates.RemoveAt(j);
                        merged = true;
                        break;
                    }
                }
            } while (merged);

            Rectangle best = Rectangle.Empty;
            int bestArea = 0;
            foreach (Rectangle candidate in candidates)
            {
                int area = candidate.Width * candidate.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = candidate;
                }
            }

            return best;
        }

        private static bool ShouldMerge(Rectangle a, Rectangle b)
        {
            const int maxGap = 4;

            bool verticalNear = b.Top <= a.Bottom + maxGap && a.Top <= b.Bottom + maxGap;
            bool horizontalNear = b.Left <= a.Right + maxGap && a.Left <= b.Right + maxGap;
            return verticalNear && horizontalNear;
        }

        /// <summary>裁剪框加 padding，并限制在图像范围内。</summary>
        private static OpenCvSharp.Rect PadAndClamp(
            Rectangle bounds, OpenCvSharp.Size imageSize, int padding)
        {
            int left = Math.Max(0, bounds.X - padding);
            int top = Math.Max(0, bounds.Y - padding);
            int right = Math.Min(imageSize.Width, bounds.Right + padding);
            int bottom = Math.Min(imageSize.Height, bounds.Bottom + padding);

            return new OpenCvSharp.Rect(
                left, top,
                Math.Max(0, right - left),
                Math.Max(0, bottom - top));
        }

        /// <summary>解析 OCR 文本：只允许出现一个方向字，出现两个不同方向视为不可信。</summary>
        private static CompassLabel ParseLabel(string text)
        {
            CompassLabel found = CompassLabel.Unknown;

            foreach (char c in text)
            {
                CompassLabel label = CompassLabelText.FromChar(c);
                if (label == CompassLabel.Unknown) continue;

                if (found == CompassLabel.Unknown)
                {
                    found = label;
                    continue;
                }

                if (found != label) return CompassLabel.Unknown;
            }

            return found;
        }

        /// <summary>
        /// 失败时落盘方向 ROI / 掩码 / OCR 输入，便于实机确认 ROI 是否漂移或颜色阈值是否失效。
        /// 有节流，避免识别持续失败时频繁写盘。
        /// </summary>
        private void TryDumpDebug(
            Mat roiImage, Mat mask, OpenCvSharp.Rect cropRect, string reason, bool force = false)
        {
            if (!DirectionSettings.EnableDebugDump) return;

            long now = DirectionClock.NowMs;
            if (!force && now - _lastDumpMs < DirectionSettings.DebugDumpIntervalMs) return;
            _lastDumpMs = now;

            try
            {
                Directory.CreateDirectory(DirectionSettings.DebugDirectory);

                Cv2.ImWrite(Path.Combine(DirectionSettings.DebugDirectory, "direction_roi.png"), roiImage);
                Cv2.ImWrite(Path.Combine(DirectionSettings.DebugDirectory, "direction_mask.png"), mask);

                if (cropRect.Width > 0 && cropRect.Height > 0)
                {
                    using Mat view = new(roiImage, cropRect);
                    using Mat crop = view.Clone();
                    Cv2.ImWrite(Path.Combine(DirectionSettings.DebugDirectory, "direction_ocr_input.png"), crop);
                }

                File.AppendAllText(
                    Path.Combine(DirectionSettings.DebugDirectory, "direction_debug.txt"),
                    $"{DateTime.Now:HH:mm:ss.fff} {reason}{Environment.NewLine}");
            }
            catch
            {
                // 调试落盘失败不能影响识别主流程
            }
        }
    }
}
