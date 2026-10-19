namespace NG_bear.core.Recognition
{
    public class OcrTextBlock
    {
        // 识别出的文字
        public string Text { get; set; } = string.Empty;

        // 文字左上角的 X 坐标
        public int X { get; set; }

        // 文字左上角的 Y 坐标
        public int Y { get; set; }

        // 置信度（0~1，越高越准）
        public float Confidence { get; set; }
    }
}