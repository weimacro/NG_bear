using OpenCvSharp;
using OpenCvSharp.Extensions;
using NG_bear.core.Window;
using System;
using System.Drawing;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.core.Capture
{
    public class BitBltScreenCapture : IScreenCapture, IDisposable
    {
        private readonly IWindowManager _windowManager;
        private readonly CaptureSettings? _settings;

        // 缓存最近一次整帧截图：登录状态机、坐标识别、账号切换共用同一个实例，
        // 同一小段时间内取图时只真正执行一次截图，其余请求从缓存帧裁剪。
        // 40ms 略小于默认截图间隔 50ms：FrameHub 每轮都能拿到新帧，
        // 同时仍能合并几路识别模块几乎同时发起的截图请求。
        private const int CacheTtlMs = 40;

        private readonly object _frameLock = new();
        private Mat? _cachedFrame;
        private long _cachedAt;
        private IntPtr _cachedHwnd;


        public BitBltScreenCapture(IWindowManager windowManager, CaptureSettings? settings = null)
        {
            _windowManager = windowManager;
            _settings = settings;
        }

        public Mat Capture(IntPtr windowHandle)
        {
            lock (_frameLock)
            {
                var frame = GetFrameLocked(windowHandle);
                // 返回副本：调用方用 using 释放，不能让它把缓存帧本身释放掉
                return frame == null || frame.Empty() ? new Mat() : frame.Clone();
            }
        }

        public Mat CaptureRegion(IntPtr windowHandle, Rectangle clientRect)
        {
            // 优先走「只截这块屏幕区域」的快速路径：坐标识别只要几百×几十像素，
            // 为它执行一次 PrintWindow 全窗口截图（几百毫秒）完全不值得。
            var direct = CaptureRegionFromScreen(windowHandle, clientRect);
            if (direct != null && !direct.Empty())
                return direct;

            // 快速路径不可用（窗口无效 / 屏幕坐标异常）时，退回共享缓存帧裁剪
            lock (_frameLock)
            {
                var frame = GetFrameLocked(windowHandle);
                if (frame == null || frame.Empty())
                    return new Mat();

                var area = Rectangle.Intersect(clientRect,
                    new Rectangle(0, 0, frame.Width, frame.Height));
                if (area.Width <= 0 || area.Height <= 0)
                    return new Mat();

                using var view = new Mat(frame,
                    new OpenCvSharp.Rect(area.X, area.Y, area.Width, area.Height));
                return view.Clone();
            }
        }

        /// <summary>
        /// 直接从屏幕拷贝客户区里的一小块。比 PrintWindow 快一个数量级，
        /// 调用方必须保证游戏窗口在前台且这块区域没有被别的窗口遮住。
        /// </summary>
        private Mat? CaptureRegionFromScreen(IntPtr windowHandle, Rectangle clientRect)
        {
            if (windowHandle == IntPtr.Zero) return null;

            var client = _windowManager.GetClientScreenRect(windowHandle);
            if (client.Width <= 0 || client.Height <= 0) return null;

            var area = Rectangle.Intersect(clientRect,
                new Rectangle(0, 0, client.Width, client.Height));
            if (area.Width <= 0 || area.Height <= 0) return null;

            try
            {
                using var bitmap = new Bitmap(area.Width, area.Height);
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.CopyFromScreen(
                        client.X + area.X, client.Y + area.Y,
                        0, 0, bitmap.Size);
                }

                var mat = BitmapConverter.ToMat(bitmap);
                if (mat.Channels() == 4)
                {
                    Mat bgr = new Mat();
                    Cv2.CvtColor(mat, bgr, ColorConversionCodes.BGRA2BGR);
                    mat.Dispose();
                    return bgr;
                }

                return mat;
            }
            catch
            {
                // 屏幕坐标越界 / 设备丢失等情况：交给缓存路径兜底
                return null;
            }
        }

        /// <summary>
        /// 取最近一帧：缓存未过期就直接复用，只有过期 / 换了窗口时才真正截图。
        /// 调用方必须持有 _frameLock。
        /// </summary>
        private Mat? GetFrameLocked(IntPtr windowHandle)
        {
            long now = Environment.TickCount64;

            if (_cachedFrame != null && !_cachedFrame.Empty()
                && _cachedHwnd == windowHandle
                && now - _cachedAt < CacheTtlMs)
            {
                return _cachedFrame;
            }

            var frame = CaptureCore(windowHandle);
            _cachedFrame?.Dispose();
            _cachedFrame = frame;
            _cachedHwnd = windowHandle;
            _cachedAt = now;
            return frame;
        }

        /// <summary>
        /// 真正执行一次截图（PrintWindow / CopyFromScreen），不做缓存。
        /// </summary>
        private Mat CaptureCore(IntPtr windowHandle)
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

        public void Dispose()
        {
            lock (_frameLock)
            {
                _cachedFrame?.Dispose();
                _cachedFrame = null;
            }
        }

        /// <summary>
        /// 截取指定窗口的客户区画面，失败返回 null。
        /// 结果图仍然是「客户区坐标系」，Mat 上的坐标即客户区坐标。
        /// 具体后端由设置决定：BitBlt / PrintWindow / CopyFromScreen。
        /// </summary>
        private Bitmap? CaptureClientArea(IntPtr windowHandle)
        {
            return (_settings?.Mode ?? CaptureMode.PrintWindow) switch
            {
                CaptureMode.CopyFromScreen => CaptureClientFromScreen(windowHandle),
                CaptureMode.BitBlt => CaptureWindowArea(windowHandle, useBitBlt: true),
                _ => CaptureWindowArea(windowHandle, useBitBlt: false),
            };
        }

        /// <summary>直接从屏幕拷贝整个客户区；要求窗口在前台且未被遮挡。</summary>
        private Bitmap? CaptureClientFromScreen(IntPtr windowHandle)
        {
            var clientRect = _windowManager.GetClientScreenRect(windowHandle);
            if (clientRect.Width <= 0 || clientRect.Height <= 0) return null;

            try
            {
                var bitmap = new Bitmap(clientRect.Width, clientRect.Height);
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.CopyFromScreen(
                        clientRect.X, clientRect.Y,
                        0, 0, bitmap.Size);
                }

                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 按窗口尺寸画一张图（BitBlt 或 PrintWindow），再裁到客户区。
        /// PrintWindow 失败时降级 CopyFromScreen；BitBlt 失败同样降级，避免返回纯黑图。
        /// </summary>
        private Bitmap? CaptureWindowArea(IntPtr windowHandle, bool useBitBlt)
        {
            var windowRect = _windowManager.GetWindowRect(windowHandle);
            if (windowRect.Width <= 0 || windowRect.Height <= 0) return null;

            using var windowBitmap = new Bitmap(windowRect.Width, windowRect.Height);
            using (var g = Graphics.FromImage(windowBitmap))
            {
                IntPtr hdc = g.GetHdc();
                bool ok;
                try
                {
                    if (useBitBlt)
                    {
                        IntPtr sourceDc = GetWindowDC(windowHandle);
                        try
                        {
                            ok = sourceDc != IntPtr.Zero && BitBlt(
                                hdc, 0, 0, windowRect.Width, windowRect.Height,
                                sourceDc, 0, 0, SRCCOPY);
                        }
                        finally
                        {
                            if (sourceDc != IntPtr.Zero)
                                ReleaseDC(windowHandle, sourceDc);
                        }
                    }
                    else
                    {
                        ok = PrintWindow(windowHandle, hdc, PW_RENDERFULLCONTENT);
                    }
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }

                // 两种窗口截图都可能失败（最小化 / 特殊渲染）：统一用屏幕拷贝兜底
                if (!ok)
                    g.CopyFromScreen(windowRect.X, windowRect.Y, 0, 0, windowRect.Size);
            }

            return CropToClientArea(windowBitmap, windowHandle, windowRect);
        }

        /// <summary>
        /// 裁掉非客户区：保证 Mat 与「客户区屏幕矩形」是同一套坐标系，
        /// 下游的坐标换算（屏幕坐标 = 客户区屏幕偏移 + 文字块坐标）才不会整体偏移。
        /// </summary>
        private Bitmap CropToClientArea(Bitmap windowBitmap, IntPtr windowHandle,
            Rectangle windowRect)
        {
            var clientRect = _windowManager.GetClientScreenRect(windowHandle);
            int offsetX = clientRect.X - windowRect.X;
            int offsetY = clientRect.Y - windowRect.Y;

            var area = Rectangle.Intersect(
                new Rectangle(offsetX, offsetY, clientRect.Width, clientRect.Height),
                new Rectangle(0, 0, windowBitmap.Width, windowBitmap.Height));

            if (area.Width <= 0 || area.Height <= 0)
                area = new Rectangle(0, 0, windowBitmap.Width, windowBitmap.Height);

            return windowBitmap.Clone(area, windowBitmap.PixelFormat);
        }
    }
}
