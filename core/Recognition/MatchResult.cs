using System.Drawing;

namespace NG_bear.core.Recognition
{
    /// <summary>
    /// 模板匹配结果。
    ///
    /// 坐标约定：X/Y 是「传入 matcher 的图像」中的像素坐标，Width/Height 是该坐标空间下的
    /// 模板尺寸。直接调用 <see cref="ITemplateMatcher.Find"/> 时相对传入的大图；经由
    /// RoiMatcher / TemplateProbe 返回时已统一换算为当前捕获帧（客户区）像素坐标。
    /// 不允许把 ROI 局部坐标直接用于点击或 HUD 定位。
    /// </summary>
    public class MatchResult
    {
        // 是否找到匹配
        public bool IsFound { get; set; }

        // 匹配位置（当前坐标空间，详见类型说明）
        public int X { get; set; }
        public int Y { get; set; }

        // 匹配矩形尺寸（当前坐标空间下的模板像素尺寸）
        public int Width { get; set; }
        public int Height { get; set; }

        // 匹配置信度（0~1，越高越匹配）
        public double Confidence { get; set; }

        /// <summary>当前坐标空间下的匹配矩形。</summary>
        public Rectangle Bounds => new(X, Y, Width, Height);
    }
}
