using OpenCvSharp;

namespace NG_bear.core.Recognition
{
    public class OcrTextBlock
    {
        // 识别出的文字
        public string Text { get; set; } = string.Empty;

        // 文字中心点的 X 坐标（与 PaddleOcrEngine 的实现保持一致）
        public int X { get; set; }

        // 文字中心点的 Y 坐标
        public int Y { get; set; }

        // 文字的外接矩形，用于精确截取某一行再回读校验
        public Rect Bounds { get; set; }

        // 置信度（0~1，越高越准）
        public float Confidence { get; set; }
    }
}
