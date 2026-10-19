using OpenCvSharp;

namespace NG_bear.core.Recognition
{
    public class OpenCvTemplateMatcher : ITemplateMatcher
    {
        // 阈值：相似度超过这个值，才认为“找到了”
        // 你自己决定设多少，比如 0.8
        private const double MatchThreshold = 0.8;

        public MatchResult Find(Mat bigImage, Mat templateImage)
        {
            // 1. 创建结果矩阵
            //    尺寸 = (大图宽 - 模板宽 + 1, 大图高 - 模板高 + 1)
            var result = new Mat(
                bigImage.Height - templateImage.Height + 1,  // 高度
                bigImage.Width - templateImage.Width + 1,    // 宽度
                MatType.CV_32FC1);

            // 2. 执行模板匹配
            //    提示：Cv2.MatchTemplate(大图, 小图, 结果矩阵, 匹配模式)
            //    匹配模式用 TemplateMatchModes.CCoeffNormed
            Cv2.MatchTemplate(bigImage, templateImage, result, TemplateMatchModes.CCoeffNormed);

            // 3. 找结果矩阵里的最大值和它的位置
            //    提示：Cv2.MinMaxLoc(result, out minVal, out maxVal, out minLoc, out maxLoc)
            Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);

            // 4. 根据 maxVal 和阈值，构造 MatchResult 并返回
            return new MatchResult
            {
                IsFound = maxVal >= MatchThreshold,
                X = maxLoc.X,
                Y = maxLoc.Y,
                Confidence = maxVal
            };
        }
    }
}