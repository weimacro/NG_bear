﻿using OpenCvSharp;

namespace NG_bear.core.Recognition
    {
    public interface IOcrEngine
    {
        // 输入一张图片，返回识别结果（检测 + 识别，适合内容位置不固定的截图）
        OcrResult Recognize(Mat image);

        // 只做文字识别、不做检测：输入必须是一条已经裁好的文字行（坐标这类固定位置文本）
        OcrResult RecognizeLine(Mat image);

        // 预加载单行识别模型并跑一次空推理：首次 RecognizeLine 需要加载模型（实测约 1.1 秒），
        // 提前在后台线程完成，避免这笔开销被算进第一次识别的耗时里。
        // 实现必须幂等、线程安全，且调用方不得在 UI 线程调用。
        void WarmUpLine();
    }
    }
