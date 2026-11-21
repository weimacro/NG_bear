using NG_bear.core.Capture;
using NG_bear.core.Recognition;
using OpenCvSharp;
using System;
using System.Drawing;
using System.Linq;
using System.Threading;

namespace NG_bear.core.Automation
{
    /// <summary>
    /// 校验器：动作执行后判断「是否生效」的唯一入口。
    ///
    /// 现在能回答三类问题：
    ///   - 区域内能不能读回期望文本（账号明文回读）；
    ///   - 区域相对基线有没有发生足够变化（密码掩码类只能这样判断）；
    ///   - 区域内有没有命中某个模板（后续任务脚本的通用断言）。
    /// 业务代码不要自己截图 + 自己写像素比较，统一走这里。
    /// </summary>
    public sealed class Verifier
    {
        /// <summary>像素差灰度阈值：低于它认为「没变」，过滤渲染噪声。</summary>
        public const double PixelDiffThreshold = 20;

        private readonly IScreenCapture _capture;
        private readonly IOcrEngine _ocr;

        public Verifier(IScreenCapture capture, IOcrEngine ocr)
        {
            _capture = capture;
            _ocr = ocr;
        }

        /// <summary>
        /// 截取客户区里的一个矩形并返回副本（失败返回 null）。客户区坐标。
        /// </summary>
        public Mat? CaptureRegion(IntPtr hwnd, Rectangle clientRect)
        {
            if (hwnd == IntPtr.Zero) return null;

            using Mat full = _capture.Capture(hwnd);
            if (full.Empty()) return null;

            int x = Math.Clamp(clientRect.X, 0, Math.Max(0, full.Width - 1));
            int y = Math.Clamp(clientRect.Y, 0, Math.Max(0, full.Height - 1));
            int width = Math.Min(clientRect.Width, full.Width - x);
            int height = Math.Min(clientRect.Height, full.Height - y);
            if (width <= 2 || height <= 2) return null;

            using var view = new Mat(full, new Rect(x, y, width, height));
            return view.Clone();
        }

        /// <summary>
        /// OCR 回读并要求「完全相等」。
        /// 用 Contains 会放过「旧内容+新内容」这种残留（旧号后面又拼上新号）。
        /// </summary>
        public bool OcrTextEquals(Mat image, string expected)
        {
            if (image == null || image.Empty() || string.IsNullOrEmpty(expected)) return false;

            OcrResult result = _ocr.Recognize(image);
            return result.Blocks.Any(b =>
                string.Equals(b.Text?.Trim(), expected, StringComparison.Ordinal));
        }

        /// <summary>区域内读回的全部文本（调试 / 通用断言用）。</summary>
        public string ReadText(Mat image)
        {
            if (image == null || image.Empty()) return "";

            OcrResult result = _ocr.Recognize(image);
            return string.Join(" ", result.Blocks.Select(b => b.Text?.Trim()).Where(t => !string.IsNullOrEmpty(t)));
        }

        /// <summary>两个同尺寸画面的像素变化量（密码掩码只能这样确认输入生效）。</summary>
        public static int ChangedPixels(Mat before, Mat after)
        {
            if (before == null || after == null) return int.MaxValue;
            if (before.Size() != after.Size()) return int.MaxValue;

            using var diff = new Mat();
            Cv2.Absdiff(before, after, diff);
            if (diff.Channels() > 1)
                Cv2.CvtColor(diff, diff, ColorConversionCodes.BGR2GRAY);

            using var mask = new Mat();
            Cv2.Threshold(diff, mask, PixelDiffThreshold, 255, ThresholdTypes.Binary);
            return Cv2.CountNonZero(mask);
        }

        /// <summary>轮询校验直到成功 / 超时；aborted 返回 true 时提前放弃。</summary>
        public bool WaitUntilVerified(Func<bool> check, int timeoutMs, int pollMs,
            Func<bool>? aborted = null)
        {
            long deadline = Environment.TickCount64 + timeoutMs;

            while (Environment.TickCount64 < deadline)
            {
                if (aborted?.Invoke() == true) return false;
                if (check()) return true;

                Thread.Sleep(pollMs);
            }

            return false;
        }
    }
}
