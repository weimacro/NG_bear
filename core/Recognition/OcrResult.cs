using System.Collections.Generic;

namespace NG_bear.core.Recognition
{
    public class OcrResult
    {
        // 所有识别到的文字块
        public List<OcrTextBlock> Blocks { get; set; } = new List<OcrTextBlock>();
    }
}
