using OpenCvSharp;
using Sdcb.PaddleOCR;
using Sdcb.PaddleInference;
using Sdcb.PaddleOCR.Models.Local;
using System;

namespace NG_bear.core.Recognition
{
    public class PaddleOcrEngine : IOcrEngine, IDisposable
    {
        private readonly PaddleOcrAll _ocr;

        public PaddleOcrEngine()
        {
            // 1. 加载内置的V5中文模型
            var model = LocalFullModels.ChineseV5;
        
            // 2. 初始化OCR引擎，使用Mkldnn加速
            _ocr = new PaddleOcrAll(model, PaddleDevice.Mkldnn())
            {
                // 必须关闭：Sdcb.PaddleOCR 3.3.1 的 GetRotateCropImage 依赖 RotatedRect.Points()/Angle
                // 的角点顺序，而该约定在 OpenCvSharp 4.13 中发生了变化，导致裁剪出的文字区域错乱，
                // 识别结果变成乱码（置信度 0.2~0.8）。关闭后走轴对齐 ROI 裁剪，屏幕水平文字识别正常（约 0.99）。
                AllowRotateDetection = false,
                Enable180Classification = false
            };
        }

        public OcrResult Recognize(Mat image)
        {
            // 如果是 4 通道，转成 3 通道
            Mat input = image;
            if (image.Channels() == 4)
            {
                input = new Mat();
                Cv2.CvtColor(image, input, ColorConversionCodes.BGRA2BGR);
            }
            input.SaveImage(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                "ocr_debug_input.png"));//额外加入的

            // 文字太小会漏检/误识：高度不足 600 时先放大 2 倍再送去识别。
            // scale 记录实际放大倍数，识别完成后用它把坐标还原回原图坐标系。
            double scale = 1.0;
            if (input.Height < 600)
            {
                Mat enlarged = new Mat();
                Cv2.Resize(input, enlarged, new Size(input.Width * 2, input.Height * 2), 0, 0, InterpolationFlags.Cubic);
                if (input != image) input.Dispose();
                input = enlarged;
                scale = 2.0;
            }

            // 不要手工做 BGR2RGB：Sdcb.PaddleOCR 内部已按 OpenCvSharp 的 BGR 约定处理三通道输入。
            // 实测直接传 BGR 与手工转 RGB 的识别结果完全一致（都受上面 AllowRotateDetection 影响），
            // 多转一次反而让识别概率变差，且 rgb 这个 Mat 未释放会持续泄漏。
            PaddleOcrResult paddleResult = _ocr.Run(input);
            var result = new OcrResult();

            foreach (PaddleOcrResultRegion region in paddleResult.Regions)
            {
                result.Blocks.Add(new OcrTextBlock
                {
                    Text = region.Text,
                    X = (int)(region.Rect.Center.X / scale),
                    Y = (int)(region.Rect.Center.Y / scale),
                    Confidence = region.Score
                });
            }

            // 如果创建了新的 Mat，释放它
            if (input != image)
            {
                input.Dispose();
            }

            return result;
        }

        public void Dispose()
        {
            _ocr?.Dispose();
        }
    }
}