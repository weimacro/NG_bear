using NG_bear.core.Platform;
using OpenCvSharp;
using System;

namespace NG_bear.Tests
{
    /// <summary>测试用帧源：每次 Acquire 返回一张新 Mat，租约释放时 Dispose。</summary>
    internal sealed class TestFrameProvider : IFrameProvider
    {
        public int Width { get; set; } = 8;
        public int Height { get; set; } = 8;

        /// <summary>true 时模拟「没有可用画面」。</summary>
        public bool Empty { get; set; }

        public int Calls { get; private set; }

        public FrameLease Acquire(int maxAgeMs)
        {
            Calls++;
            if (Empty) return default;

            var image = new Mat(Height, Width, MatType.CV_8UC3, Scalar.All(0));
            return new FrameLease(image, new IntPtr(1), Calls, Environment.TickCount64, image.Dispose);
        }
    }
}
