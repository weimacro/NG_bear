using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NG_bear.core.Recognition
{
    public class MatchResult
    {
        // 是否找到匹配
        public bool IsFound { get; set; }

        // 匹配位置（相对于大图左上角的坐标）
        public int X { get; set; }
        public int Y { get; set; }

        // 匹配置信度（0~1，越高越匹配）
        public double Confidence { get; set; }
    }
}
