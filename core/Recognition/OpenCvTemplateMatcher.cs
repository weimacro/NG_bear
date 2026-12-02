using OpenCvSharp;

namespace NG_bear.core.Recognition
{
    public class OpenCvTemplateMatcher : ITemplateMatcher
    {
        public MatchResult Find(Mat bigImage, Mat templateImage, double threshold = 0.8)
        {
            // 空图或模板比大图还大：直接当作没找到，避免 MatchTemplate 抛异常
            if (bigImage.Empty() || templateImage.Empty()
                || templateImage.Width > bigImage.Width
                || templateImage.Height > bigImage.Height)
            {
                return new MatchResult
                {
                    IsFound = false,
                    X = 0,
                    Y = 0,
                    Width = templateImage.Width,
                    Height = templateImage.Height,
                    Confidence = 0,
                };
            }

            // 结果矩阵的尺寸固定，用完必须释放（之前没有 using，每轮都泄漏一块内存）
            using var result = new Mat(
                bigImage.Height - templateImage.Height + 1,
                bigImage.Width - templateImage.Width + 1,
                MatType.CV_32FC1);

            // 统一用归一化相关系数：0~1，跨模板可比较（状态机按置信度择优依赖这一点）
            Cv2.MatchTemplate(bigImage, templateImage, result, TemplateMatchModes.CCoeffNormed);

            Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);

            return new MatchResult
            {
                IsFound = maxVal >= threshold,
                X = maxLoc.X,
                Y = maxLoc.Y,
                Width = templateImage.Width,
                Height = templateImage.Height,
                Confidence = maxVal
            };
        }
    }
}
