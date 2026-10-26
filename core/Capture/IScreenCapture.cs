﻿using OpenCvSharp;
using System;
using System.Drawing;

namespace NG_bear.core.Capture
{
    public interface IScreenCapture
    {
        Mat Capture(IntPtr windowHandle);

        /// <summary>
        /// 复用最近一次整帧截图，只返回客户区内指定矩形的裁剪结果（客户端坐标）。
        /// 多个识别模块共用同一个 IScreenCapture 时，短时间内的多次请求只会真正截图一次，
        /// 其余请求直接从缓存帧上裁剪，避免重复调用 PrintWindow。
        /// </summary>
        Mat CaptureRegion(IntPtr windowHandle, Rectangle clientRect);
    }
}
