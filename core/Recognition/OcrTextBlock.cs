namespace NG_bear.core.Recognition
{
    public class OcrTextBlock
    {
        // 识别出的文字
        public string Text { get; set; } = string.Empty;


        // 置信度（0~1，越高越准）
        public float Confidence { get; set; }
    }
}
