using System.Collections.Generic;

namespace NG_bear.core.Recognition
{
    public class OcrResult
    {
        // 所有识别到的文字块
        public List<OcrTextBlock> Blocks { get; set; } = new List<OcrTextBlock>();

        // 便捷属性：把所有文字拼成一个字符串
        public string FullText
        {
            get
            {
                var text = "";
                foreach (var block in Blocks)
                {
                    text += block.Text;
                }
                return text;
            }
        }
    }
}