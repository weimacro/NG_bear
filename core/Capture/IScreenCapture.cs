using OpenCvSharp;

namespace NG_bear.core.Capture
{
    public interface IScreenCapture
    {
        Mat Capture(IntPtr windowHandle);
    }
}
