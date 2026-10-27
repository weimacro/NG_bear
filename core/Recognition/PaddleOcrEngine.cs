using OpenCvSharp;
using Sdcb.PaddleOCR;
using Sdcb.PaddleInference;
using Sdcb.PaddleOCR.Models.Local;
using System;

namespace NG_bear.core.Recognition
{
    public class PaddleOcrEngine : IOcrEngine, IDisposable
    {
        // 延迟初始化：应用启动时只创建这个对象，真正的模型加载推迟到第一次识别。
        // 模型加载约 1.5s，而登录界面出现前不需要 OCR，没必要让主界面启动等它。
        // Lazy 默认线程安全，状态机线程和账号切换同时首次调用也只会加载一次。
        private readonly Lazy<PaddleOcrAll> _ocr = new(CreateEngine);

        // Paddle 的推理器不是线程安全的：坐标识别循环和账号切换可能同时调 Recognize，
        // 这里串行化 Run，避免并发访问原生预测器
        private readonly object _gate = new();

        // 单行识别器：自己持有 predictor，不做 clone，专供坐标这类固定 ROI 文本使用
        private readonly Lazy<PaddleLineRecognizer> _lineRecognizer =
            new(() => new PaddleLineRecognizer());

        private static PaddleOcrAll CreateEngine()
        {
            // 1. 加载内置的V5中文模型
            var model = LocalFullModels.ChineseV5;

            // 2. 初始化OCR引擎，使用Mkldnn加速
            return new PaddleOcrAll(model, PaddleDevice.Mkldnn())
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

            // 不再对小图做 2 倍放大：坐标 ROI 只有几百像素宽，放大后输入像素翻 4 倍，
            // 推理时间也成倍增加，是识别慢的主要来源之一。原图直接送 OCR。
            // 不要手工做 BGR2RGB：Sdcb.PaddleOCR 内部已按 OpenCvSharp 的 BGR 约定处理三通道输入。
            PaddleOcrResult paddleResult;
            lock (_gate)
            {
                paddleResult = _ocr.Value.Run(input);
            }
            var result = new OcrResult();

            foreach (PaddleOcrResultRegion region in paddleResult.Regions)
            {
                var bounds = region.Rect.BoundingRect();
                result.Blocks.Add(new OcrTextBlock
                {
                    Text = region.Text,
                    X = (int)region.Rect.Center.X,
                    Y = (int)region.Rect.Center.Y,
                    Bounds = new Rect(
                        (int)bounds.X,
                        (int)bounds.Y,
                        (int)bounds.Width,
                        (int)bounds.Height),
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

        public OcrResult RecognizeLine(Mat image)
        {
            var result = new OcrResult();
            if (image.Empty()) return result;

            (string text, float score) line;
            lock (_gate)
            {
                line = _lineRecognizer.Value.Recognize(image);
            }

            result.Blocks.Add(new OcrTextBlock
            {
                Text = line.text,
                X = image.Width / 2,
                Y = image.Height / 2,
                Bounds = new Rect(0, 0, image.Width, image.Height),
                Confidence = line.score
            });
            return result;
        }

        public void WarmUpLine()
        {
            // Lazy 保证模型只创建一次；这里再跑一张小白图，把推理图（内存池、
            // MKLDNN primitive）也一并建好。否则第一次真实识别仍会有一次额外尖峰。
            lock (_gate)
            {
                PaddleLineRecognizer recognizer = _lineRecognizer.Value;
                using var probe = new Mat(
                    new OpenCvSharp.Size(64, 24), MatType.CV_8UC3, new Scalar(255, 255, 255));
                recognizer.Recognize(probe);
            }
        }

        public void Dispose()
        {
            // 从没识别过就没加载模型，也就没有需要释放的原生资源
            if (_ocr.IsValueCreated)
                _ocr.Value.Dispose();

            if (_lineRecognizer.IsValueCreated)
                _lineRecognizer.Value.Dispose();
        }
    }
}