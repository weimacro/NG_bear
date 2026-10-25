using OpenCvSharp;
using OpenCvSharp.Extensions;
using NG_bear.core.Window;
using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace NG_bear.core.Capture
{
    public class BitBltScreenCapture : IScreenCapture
    {
        private readonly IWindowManager _windowManager;

        // 引入 PrintWindow API：强制向窗口索要画面，
        // 能拿到 DirectComposition / 硬件加速（DirectX）渲染的最新结果，
        // 不再依赖屏幕合成，窗口被遮挡时也能截到内容
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        // PW_RENDERFULLCONTENT = 0x00000002，专用于截取 DirectComposition / 硬件加速窗口
        private const uint PW_RENDERFULLCONTENT = 0x00000002;

        // 主屏尺寸：GetSystemMetrics(0/1) 返回物理像素，和 CopyFromScreen 的坐标一致
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private const int SM_CXSCREEN = 0;
        private const int SM_CYSCREEN = 1;

        public BitBltScreenCapture(IWindowManager windowManager)
        {
            _windowManager = windowManager;
        }

        public Mat Capture(IntPtr windowHandle)
        {
            // 传了窗口句柄：只截这个窗口的客户区（游戏画面，不含标题栏和边框）
            // 传 IntPtr.Zero：截整个主屏，保持「截图测试」按钮原来的行为
            Bitmap? bitmap;

            if (windowHandle == IntPtr.Zero)
            {
                // 截全屏不需要 PrintWindow，直接 Copy
                int screenWidth = GetSystemMetrics(SM_CXSCREEN);
                int screenHeight = GetSystemMetrics(SM_CYSCREEN);
                if (screenWidth <= 0 || screenHeight <= 0)
                    return new Mat();

                bitmap = new Bitmap(screenWidth, screenHeight);
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.CopyFromScreen(0, 0, 0, 0, new System.Drawing.Size(screenWidth, screenHeight));
                }
            }
            else
            {
                bitmap = CaptureClientArea(windowHandle);
                if (bitmap == null) return new Mat();
            }

            var mat = BitmapConverter.ToMat(bitmap);
            bitmap.Dispose();

            // 统一转成 3 通道 BGR，避免下游（模板匹配、OCR）类型不匹配
            if (mat.Channels() == 4)
            {
                Mat bgr = new Mat();
                Cv2.CvtColor(mat, bgr, ColorConversionCodes.BGRA2BGR);
                mat.Dispose();
                return bgr;
            }

            return mat;
        }

        /// <summary>
        /// 截取指定窗口的客户区画面，失败返回 null。
        /// 结果图仍然是「客户区坐标系」，Mat 上的坐标即客户区坐标。
        /// </summary>
        private Bitmap? CaptureClientArea(IntPtr windowHandle)
        {
            var windowRect = _windowManager.GetWindowRect(windowHandle);
            var clientRect = _windowManager.GetClientScreenRect(windowHandle);

            if (windowRect.Width <= 0 || windowRect.Height <= 0) return null;
            if (clientRect.Width <= 0 || clientRect.Height <= 0) return null;

            // PrintWindow 默认画的是「整个窗口」（含标题栏和边框），
            // 所以先按窗口尺寸开画布，稍后再裁掉非客户区
            using var windowBitmap = new Bitmap(windowRect.Width, windowRect.Height);
            using (var g = Graphics.FromImage(windowBitmap))
            {
                IntPtr hdc = g.GetHdc();
                bool ok;
                try
                {
                    ok = PrintWindow(windowHandle, hdc, PW_RENDERFULLCONTENT);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }

                // PrintWindow 失败时降级用 CopyFromScreen（推流/兼容模式下仍可用）
                if (!ok)
                {
                    g.CopyFromScreen(windowRect.X, windowRect.Y, 0, 0, windowRect.Size);
                }
            }

            // 裁掉非客户区：保证 Mat 与「客户区屏幕矩形」是同一套坐标系，
            // 下游的坐标换算（屏幕坐标 = 客户区屏幕偏移 + 文字块坐标）才不会整体偏移
            int offsetX = clientRect.X - windowRect.X;
            int offsetY = clientRect.Y - windowRect.Y;

            var area = Rectangle.Intersect(
                new Rectangle(offsetX, offsetY, clientRect.Width, clientRect.Height),
                new Rectangle(0, 0, windowRect.Width, windowRect.Height));

            if (area.Width <= 0 || area.Height <= 0)
                area = new Rectangle(0, 0, windowRect.Width, windowRect.Height);

            return windowBitmap.Clone(area, windowBitmap.PixelFormat);
        }
    }
}
