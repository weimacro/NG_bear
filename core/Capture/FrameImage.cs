using OpenCvSharp;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NG_bear.core.Capture
{
    /// <summary>OpenCV 帧 → WPF 可显示的冻结位图。转换会复制像素，之后 Mat 可以安全释放。</summary>
    public static class FrameImage
    {
        public static BitmapSource ToBitmapSource(Mat frame)
        {
            Mat source = frame;
            Mat? clone = null;

            if (!frame.IsContinuous())
            {
                clone = frame.Clone();
                source = clone;
            }

            try
            {
                int stride = (int)source.Step();
                BitmapSource bitmap = BitmapSource.Create(
                    source.Width, source.Height,
                    96, 96,
                    PixelFormats.Bgr24, null,
                    source.Data, stride * source.Height, stride);

                bitmap.Freeze();
                return bitmap;
            }
            finally
            {
                clone?.Dispose();
            }
        }
    }
}
