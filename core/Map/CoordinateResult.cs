namespace NG_bear.core.Map
{
    public class CoordinateResult
    {
        public bool IsFound { get; set; }
        public int X { get; set; }
        public int Y { get; set; } // 平面 Y（南北）
        public int Z { get; set; } // 高度（东西/垂直）
        public string WorldName { get; set; } = "";
        public int WorldNumber { get; set; }
        public string RawText { get; set; } = "";

        /// <summary>OCR 行置信度（0~1）；用于日志与过滤，不参与坐标计算。</summary>
        public double Confidence { get; set; }
    }
}
