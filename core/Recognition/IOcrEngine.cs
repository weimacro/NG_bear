using OpenCvSharp;

namespace NG_bear.core.Recognition
    {
    public interface IOcrEngine
    {
        // 输入一张图片，返回识别结果
        OcrResult Recognize(Mat image);
    }
    }