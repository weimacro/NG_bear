﻿using OpenCvSharp;

namespace NG_bear.core.Recognition
    {
    public interface IOcrEngine
    {
        // 输入一张图片，返回识别结果（检测 + 识别，适合内容位置不固定的截图）
        OcrResult Recognize(Mat image);

        // 只做文字识别、不做检测：输入必须是一条已经裁好的文字行（坐标这类固定位置文本）
        OcrResult RecognizeLine(Mat image);
    }
    }
