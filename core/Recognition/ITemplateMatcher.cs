using OpenCvSharp;

namespace NG_bear.core.Recognition
{
    public interface ITemplateMatcher
    {
        /// <summary>
        /// 在大图里找模板。
        /// </summary>
        /// <param name="threshold">相似度阈值，调用方可按目标单独收紧/放宽</param>
        /// <param name="mode">匹配模式，默认 CCoeffNormed</param>
        MatchResult Find(Mat bigImage, Mat templateImage, double threshold = 0.8,
            TemplateMatchModes mode = TemplateMatchModes.CCoeffNormed);
    }
}
