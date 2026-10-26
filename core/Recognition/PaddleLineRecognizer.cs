using OpenCvSharp;
using Sdcb.PaddleInference;
using Sdcb.PaddleOCR.Models;
using Sdcb.PaddleOCR.Models.Local;
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NG_bear.core.Recognition
{
    /// <summary>
    /// 单行文字识别器：直接复用同一个 PaddlePredictor，不做 clone。
    ///
    /// Sdcb.PaddleOCR 的 PaddleOcrAll.Run / PaddleOcrRecognizer.Run 每次都会内部
    /// `predictor.Clone()`；实测在这台机器上克隆识别器约 210ms、检测器约 160ms，
    /// 单次 OCR 因此被拖到 600ms+。坐标识别只需要识别一条已经裁好的文字，
    /// 不需要检测模型，所以这里自己持有 predictor 直接跑识别 + CTC 解码。
    /// 实测同样一条坐标文字：20~35ms。
    /// </summary>
    public sealed class PaddleLineRecognizer : IDisposable
    {
        private readonly RecognizationModel _model;
        private readonly PaddlePredictor _predictor;

        public PaddleLineRecognizer()
        {
            _model = LocalFullModels.ChineseV5.RecognizationModel;

            var config = _model.CreateConfig();
            _model.ConfigureDevice(config, PaddleDevice.Mkldnn());
            _predictor = config.CreatePredictor();
        }

        /// <summary>识别一条文字行（调用方保证已经裁到文字区域，且同一时间只有一个线程调用）</summary>
        public (string Text, float Score) Recognize(Mat image)
        {
            int modelHeight = _model.Shape.Height;
            int maxWidth = Math.Max(1, (int)Math.Ceiling(1.0 * image.Width / image.Height * modelHeight));

            using Mat channel3 = image.Channels() switch
            {
                4 => image.CvtColor(ColorConversionCodes.RGBA2BGR),
                1 => image.CvtColor(ColorConversionCodes.GRAY2RGB),
                3 => image.Clone(),
                var x => throw new InvalidOperationException($"不支持 {x} 通道的图片")
            };

            using Mat resized = ResizePadding(channel3, modelHeight, maxWidth);
            using Mat normalized = Normalize(resized);

            using (PaddleTensor input = _predictor.GetInputTensor(_predictor.InputNames[0]))
            {
                input.Shape = new[] { 1, 3, modelHeight, maxWidth };
                input.SetData(ExtractMat(normalized, modelHeight, maxWidth));
            }

            if (!_predictor.Run())
                throw new InvalidOperationException("Paddle 文字识别执行失败");

            using PaddleTensor output = _predictor.GetOutputTensor(_predictor.OutputNames[0]);
            float[] data = output.GetData<float>();
            int[] shape = output.Shape;

            int labelCount = shape[2];
            int charCount = shape[1];

            GCHandle handle = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                IntPtr ptr = handle.AddrOfPinnedObject();
                var sb = new StringBuilder();
                int lastIndex = 0;
                float score = 0;

                for (int n = 0; n < charCount; n++)
                {
                    using Mat prob = Mat.FromPixelData(1, labelCount, MatType.CV_32FC1,
                        ptr + n * labelCount * sizeof(float));

                    int[] maxIdx = new int[2];
                    prob.MinMaxIdx(out _, out double maxVal, new int[0], maxIdx);

                    // CTC 解码：跳过 blank(0) 和连续重复字符
                    if (maxIdx[1] > 0 && !(n > 0 && maxIdx[1] == lastIndex))
                    {
                        score += (float)maxVal;
                        sb.Append(_model.GetLabelByIndex(maxIdx[1]));
                    }
                    lastIndex = maxIdx[1];
                }

                return (sb.ToString(), sb.Length == 0 ? 0 : score / sb.Length);
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>按模型高度等比缩放，右侧补灰边到统一宽度</summary>
        private static Mat ResizePadding(Mat src, int height, int targetWidth)
        {
            float ratio = 1.0f * src.Width / src.Height;
            int width = (int)Math.Ceiling(height * ratio);

            if (width == targetWidth)
                return src.Resize(new Size(width, height));

            using Mat resized = src.Resize(new Size(width, height));
            return resized.CopyMakeBorder(0, 0, 0, targetWidth - width,
                BorderTypes.Constant, Scalar.Gray);
        }

        /// <summary>识别模型的输入归一化：/255 后按 (x-0.5)/0.5 调整</summary>
        private static Mat Normalize(Mat src)
        {
            using Mat normalized = new();
            src.ConvertTo(normalized, MatType.CV_32FC3, 1.0 / 255);

            Mat[] bgr = normalized.Split();
            for (int i = 0; i < bgr.Length; i++)
                bgr[i].ConvertTo(bgr[i], MatType.CV_32FC1, 2.0, -1.0);

            Mat dest = new();
            Cv2.Merge(bgr, dest);
            foreach (Mat channel in bgr) channel.Dispose();
            return dest;
        }

        /// <summary>把 HWC 的 Mat 拆成 CHW 的 float 数组</summary>
        private static float[] ExtractMat(Mat src, int height, int width)
        {
            float[] result = new float[3 * width * height];
            GCHandle handle = GCHandle.Alloc(result, GCHandleType.Pinned);
            try
            {
                IntPtr ptr = handle.AddrOfPinnedObject();
                for (int c = 0; c < 3; c++)
                {
                    using Mat dest = Mat.FromPixelData(height, width, MatType.CV_32FC1,
                        ptr + c * height * width * sizeof(float));
                    Cv2.ExtractChannel(src, dest, c);
                }
                return result;
            }
            finally
            {
                handle.Free();
            }
        }

        public void Dispose() => _predictor.Dispose();
    }
}
