using NG_bear.core.Capture;
using NG_bear.core.Logging;
using NG_bear.core.Recognition;
using NG_bear.core.Window;
using OpenCvSharp;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace NG_bear.core.Map
{
    public class CoordinateRecognizer
    {
        private readonly IWindowManager _windowManager;
        private readonly IScreenCapture _capture;
        private readonly IOcrEngine _ocrEngine;
        private readonly ILogService _logService;

        // 补全你的 12 个世界名
        private readonly string[] _worldNames = {
            "天空之城", "主世界", "暮色森林", "极寒之境", "炽热大陆", "遗忘之境",
            "米德加德", "无界之地", "艾芙海姆", "尼伯龙根", "无尽之海", "群星之界"
        };

        // 坐标识别 ROI：右上角整条坐标行（世界名 + 坐标），右对齐到客户区右边缘。
        // 实测 1904x1067 的客户区里，坐标文字在 x≈1542..1795、y≈22..49：
        // 旧的 250x40 会裁掉下半截（逗号跟着丢）和右括号，OCR 自然认不出来。
        // 现在从 75% 宽处一直取到右边缘，高度至少 64px，保证上下不裁字。
        private const double RoiLeftRatio = 0.77;
        private const double RoiHeightRatio = 0.05;
        private const int RoiMinHeight = 64;

        // 文字行裁剪：坐标文字是「白色填充 + 黑色描边」。
        // 只用白色做掩码会被游戏里的云干扰（云和文字一样白），
        // 只用黑色做掩码又会被树木/地形干扰。
        // 这里要求一个像素附近同时存在「白」和「黑」（各自膨胀 2px 后取交集），
        // 云只有白、树只有黑，都会被排除掉，只剩白字黑边的文字。
        private const int WhiteTextThreshold = 220;
        private const int DarkOutlineThreshold = 80;
        private const int TextMaskDilateSize = 5;
        private const int MinTextRowPixels = 500;
        private const double MinTextRowRatio = 0.25;
        private const int MinTextColPixels = 3;
        private const int TextLinePadding = 6;

        // 识别失败时的调试输出目录：带 ROI 框的整屏截图 + ROI 原图，覆盖写入
        private static readonly string DebugDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NG_bear", "debug");
        private const int DebugDumpIntervalMs = 2000;
        private long _lastDumpTick;

        // 裁剪失败日志的节流：文字淡出时会连续失败，不刷日志
        private const int CropFailLogIntervalMs = 1000;
        private long _lastCropFailLogTick;

        // OCR 行置信度下限：低于它说明这一帧很可能读花了，直接丢弃比带错坐标进地图更安全
        private const double MinLineConfidence = 0.5;
        private long _lastLowConfidenceLogTick;

        public CoordinateRecognizer(
            IWindowManager windowManager,
            IScreenCapture capture,
            IOcrEngine ocrEngine,
            ILogService logService)
        {
            _windowManager = windowManager;
            _capture = capture;
            _ocrEngine = ocrEngine;
            _logService = logService;
        }

        public CoordinateResult Recognize()
            => Recognize(_windowManager.FindWindow(GameProfile.ProcessName));

        /// <summary>
        /// 识别指定窗口的坐标（多开时由调用方传入实例句柄，避免总读第一个窗口）。
        /// 前置条件仍是「窗口存在、未最小化、在前台」：后台窗口不识别。
        /// </summary>
        public CoordinateResult Recognize(IntPtr hwnd)
        {
            var result = new CoordinateResult();

            // 前置检查：窗口存在、未最小化、在前台
            if (hwnd == IntPtr.Zero || _windowManager.IsWindowMinimized(hwnd) || !_windowManager.IsForeground(hwnd))
                return result;

            // 坐标是几百×几十像素的小区域：用 CaptureRegion 直接从屏幕拷贝这一块
            // （比 PrintWindow 全窗口截图快一个数量级）；直采失败时 CaptureRegion 会退回共享缓存帧裁剪。
            var client = _windowManager.GetClientScreenRect(hwnd);
            if (client.Width <= 0 || client.Height <= 0) return result;

            // 1. 裁剪 ROI（右上角坐标区，参数见类顶部的常量）
            int roiX = (int)(client.Width * RoiLeftRatio);
            int roiY = 0;
            // 右边界直接贴到客户区右边缘：坐标文字一直排到最右侧，右括号不能被裁掉
            int roiW = client.Width - roiX;
            int roiH = Math.Min(client.Height, Math.Max(RoiMinHeight, (int)(client.Height * RoiHeightRatio)));
            if (roiW <= 0 || roiH <= 0) return result;

            var roiRect = new System.Drawing.Rectangle(roiX, roiY, roiW, roiH);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var roi = _capture.CaptureRegion(hwnd, roiRect);
            long captureMs = sw.ElapsedMilliseconds;
            if (roi.Empty()) return result;

            // 2. 先裁到文字行再识别：识别模型不做检测，输入必须紧贴文字，
            // 整块 ROI 上下留白太多时模型会把字缩得很小，直接识别为空
            using var line = CropTextLine(roi);
            if (line.Empty())
            {
                // 本帧文字还没渲染出来 / 太暗：直接跳过。
                // 绝不能退回整块 ROI——模型在带大量留白的 ROI 上会输「306673,2,4」这种残缺数字，
                // 比这一帧不识别更糟（跳跃拦截也救不回来）。
                long now = Environment.TickCount64;
                if (now - _lastCropFailLogTick >= CropFailLogIntervalMs)
                {
                    _lastCropFailLogTick = now;
                    _logService.Detail("坐标", "文字行裁剪失败，跳过本帧");
                }
                return result;
            }

            var ocrInput = line;

            // 预处理只做灰度，不做二值化、不做放大：
            // 实测（同一帧坐标）灰度原图能读对 6660，Otsu 只剩 660、二值化后会丢更多位；
            // 2 倍放大后再被模型缩回 48 高，反而把连续相同的数字（666）挤成一个。
            using var gray = new Mat();
            Cv2.CvtColor(ocrInput, gray, ColorConversionCodes.BGR2GRAY);

            sw.Restart();
            var ocrResult = _ocrEngine.RecognizeLine(gray);
            long ocrMs = sw.ElapsedMilliseconds;

            // 耗时拆开记录：截图 / OCR 各自多少，一眼能看出瓶颈在哪一段
            _logService.Detail("坐标耗时",
                $"截图 {captureMs}ms，OCR {ocrMs}ms，输入 {ocrInput.Width}x{ocrInput.Height}");

            // 1) 置信度闸门：OCR 读花时（数字粘连/漏字）分数会明显偏低，直接丢这一帧，
            //    不要拿可疑坐标去喂地图和轨迹（后续 CoordinateChangeTracker 还会再做跳变确认）
            double lineConfidence = ocrResult.Blocks.Count > 0 ? ocrResult.Blocks[0].Confidence : 0;
            result.Confidence = lineConfidence;
            if (lineConfidence > 0 && lineConfidence < MinLineConfidence)
            {
                long now = Environment.TickCount64;
                if (now - _lastLowConfidenceLogTick >= CropFailLogIntervalMs)
                {
                    _lastLowConfidenceLogTick = now;
                    _logService.Detail("坐标",
                        $"OCR 置信度过低（{lineConfidence:F2}），丢弃本帧：\"{string.Join(" ", ocrResult.Blocks.Select(b => b.Text))}\"");
                }

                return result;
            }

            // OCR 可能把世界名和坐标拆成多个块，先拼成一段文本，再统一找数字串
            string allText = string.Join(" ", ocrResult.Blocks.Select(b => b.Text));
            result.RawText = allText;

            // 3. 解析：OCR 可能漏逗号、把世界编号和坐标粘在一起，
            // 所以不再依赖分隔符，直接取文本里最后 3 个数字串作为 (X, Z, Y)。
            // 世界编号排在坐标前面，会被自然跳过。
            var numbers = Regex.Matches(allText, @"[-−]?\d+");

            int x = 0, z = 0, y = 0;
            bool parsed = numbers.Count >= 3
                && TryParseInt(numbers[numbers.Count - 3].Value, out x)
                && TryParseInt(numbers[numbers.Count - 2].Value, out z)
                && TryParseInt(numbers[numbers.Count - 1].Value, out y);

            // 4. 越界拦截：X/Y 是平面坐标（0~9999），Z 是高度（最多三位），
            // 任何一项超范围都说明数字粘连或漏读，整帧丢弃
            bool inRange = parsed
                && x >= 0 && x <= 9999
                && y >= 0 && y <= 9999
                && Math.Abs(z) <= 999;

            if (!inRange)
            {
                // 只有失败时才额外取一张整帧做调试（正常识别只拷 ROI，不复制整屏）
                using var full = _capture.Capture(hwnd);
                if (!full.Empty())
                    DumpDebug(full, roiRect, allText, gray);
                return result;
            }

            result.IsFound = true;
            result.X = x;
            result.Z = z;
            result.Y = y;

            // 5. 解析世界名和编号：编号只取紧跟名字的 1~2 位数字，
            // 并排除后面还连着数字的情况（防止把坐标开头的数字当成编号）
            foreach (var name in _worldNames)
            {
                if (allText.Contains(name))
                {
                    result.WorldName = name;
                    var numMatch = Regex.Match(allText,
                        Regex.Escape(name) + @"[\s·\-－—]*(\d{1,2})(?!\d)");
                    if (numMatch.Success && int.TryParse(numMatch.Groups[1].Value, out int worldNumber))
                        result.WorldNumber = worldNumber;
                    break;
                }
            }

            return result;
        }

        /// <summary>
        /// 在 ROI 里找出主文字行并裁剪。
        ///
        /// 用「白填充 + 黑描边」双掩码定位文字，云和地形都会被排除；
        /// 再取白像素最多的那一行向上下扩展，避免方向箭头被框进来。
        /// 找不到时返回空 Mat，调用方应跳过本帧（不能再退回整块 ROI）。
        /// </summary>
        private static Mat CropTextLine(Mat roi)
        {
            if (roi.Empty()) return new Mat();

            using var gray = new Mat();
            Cv2.CvtColor(roi, gray, ColorConversionCodes.BGR2GRAY);

            using var white = new Mat();
            Cv2.Threshold(gray, white, WhiteTextThreshold, 255,
                ThresholdTypes.Binary);

            using var dark = new Mat();
            Cv2.Threshold(gray, dark, DarkOutlineThreshold, 255,
                ThresholdTypes.BinaryInv);

            using var kernel = Cv2.GetStructuringElement(
                MorphShapes.Rect, new Size(TextMaskDilateSize, TextMaskDilateSize));

            using var whiteNear = new Mat();
            using var darkNear = new Mat();
            Cv2.Dilate(white, whiteNear, kernel);
            Cv2.Dilate(dark, darkNear, kernel);

            // 只有「附近既有白又有黑」的区域才算文字：云（纯白）、树（纯黑）都不满足
            using var mask = new Mat();
            Cv2.BitwiseAnd(whiteNear, darkNear, mask);

            using var rowSums = new Mat();
            Cv2.Reduce(mask, rowSums, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32S);

            int rows = rowSums.Rows;
            int peakRow = 0;
            int peakCount = 0;
            for (int y = 0; y < rows; y++)
            {
                int count = rowSums.At<int>(y, 0);
                if (count > peakCount)
                {
                    peakCount = count;
                    peakRow = y;
                }
            }

            // 整行都找不到文字：说明这一帧文字还没渲染出来
            if (peakCount < MinTextRowPixels) return new Mat();

            int rowThreshold = Math.Max(2, (int)(peakCount * MinTextRowRatio));
            int top = peakRow;
            int bottom = peakRow;
            while (top > 0 && rowSums.At<int>(top - 1, 0) >= rowThreshold) top--;
            while (bottom < rows - 1 && rowSums.At<int>(bottom + 1, 0) >= rowThreshold) bottom++;

            using var band = new Mat(mask,
                new OpenCvSharp.Rect(0, top, mask.Width, bottom - top + 1));
            using var colSums = new Mat();
            Cv2.Reduce(band, colSums, ReduceDimension.Row, ReduceTypes.Sum, MatType.CV_32S);

            int cols = colSums.Cols;
            int left = -1, right = -1;
            for (int x = 0; x < cols; x++)
            {
                if (colSums.At<int>(0, x) >= MinTextColPixels)
                {
                    if (left < 0) left = x;
                    right = x;
                }
            }
            if (left < 0) return new Mat();

            int x0 = Math.Max(0, left - TextLinePadding);
            int y0 = Math.Max(0, top - TextLinePadding);
            int x1 = Math.Min(roi.Width - 1, right + TextLinePadding);
            int y1 = Math.Min(roi.Height - 1, bottom + TextLinePadding);

            using var view = new Mat(roi, new OpenCvSharp.Rect(
                x0, y0, x1 - x0 + 1, y1 - y0 + 1));
            return view.Clone();
        }

        /// <summary>
        /// 识别失败时的调试输出：写三张图到 %AppData%\NG_bear\debug\（覆盖写入）
        ///   coord_full.png       —— 整屏截图 + 绿色 ROI 框，用来看框的位置对不对
        ///   coord_roi.png        —— ROI 原图
        ///   coord_ocr_input.png  —— 灰度化后真正送进 OCR 的文字行
        /// 2 秒最多落一次盘，避免高速循环把磁盘写爆。
        /// </summary>
        private void DumpDebug(Mat full, System.Drawing.Rectangle roiRect,
            string ocrText, Mat ocrInput)
        {
            long now = Environment.TickCount64;
            if (now - _lastDumpTick < DebugDumpIntervalMs) return;
            _lastDumpTick = now;

            try
            {
                Directory.CreateDirectory(DebugDirectory);

                var cvRect = new OpenCvSharp.Rect(
                    roiRect.X, roiRect.Y, roiRect.Width, roiRect.Height);

                using (var annotated = full.Clone())
                {
                    Cv2.Rectangle(annotated, cvRect, new Scalar(0, 255, 0), 2);
                    Cv2.ImWrite(Path.Combine(DebugDirectory, "coord_full.png"), annotated);
                }

                using (var roi = new Mat(full, cvRect))
                {
                    Cv2.ImWrite(Path.Combine(DebugDirectory, "coord_roi.png"), roi);
                }

                if (!ocrInput.Empty())
                {
                    Cv2.ImWrite(Path.Combine(DebugDirectory, "coord_ocr_input.png"), ocrInput);
                }

                _logService.Detail("坐标",
                    $"未识别到坐标：OCR=\"{ocrText}\"，ROI={roiRect}，截图已保存到 {DebugDirectory}");
            }
            catch (Exception ex)
            {
                _logService.Detail("坐标", $"调试截图保存失败: {ex.Message}");
            }
        }

        // 用 TryParse 而不是 Parse：OCR 万一给出超长数字串，Parse 会抛 OverflowException，
        // 这里直接当成「本帧没识别到」，交给下一轮
        private static bool TryParseInt(string val, out int value)
            => int.TryParse(val.Replace('−', '-'), out value);
    }
}
