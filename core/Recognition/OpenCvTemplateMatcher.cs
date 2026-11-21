using OpenCvSharp;

namespace NG_bear.core.Recognition
{
    public class OpenCvTemplateMatcher : ITemplateMatcher
    {
        public MatchResult Find(Mat bigImage, Mat templateImage, double threshold = 0.8,
            TemplateMatchModes mode = TemplateMatchModes.CCoeffNormed)
        {
            // 空图或模板比大图还大：直接当作没找到，避免 MatchTemplate 抛异常
            if (bigImage.Empty() || templateImage.Empty()
                || templateImage.Width > bigImage.Width
                || templateImage.Height > bigImage.Height)
            {
                return new MatchResult { IsFound = false, X = 0, Y = 0, Confidence = 0 };
            }

            // 结果矩阵的尺寸固定，用完必须释放（之前没有 using，每轮都泄漏一块内存）
            using var result = new Mat(
                bigImage.Height - templateImage.Height + 1,
                bigImage.Width - templateImage.Width + 1,
                MatType.CV_32FC1);

            Cv2.MatchTemplate(bigImage, templateImage, result, mode);

            Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);

            return new MatchResult
            {
                IsFound = maxVal >= threshold,
                X = maxLoc.X,
                Y = maxLoc.Y,
                Confidence = maxVal
            };
        }
    }
}
