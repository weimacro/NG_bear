using OpenCvSharp;
using System;

namespace NG_bear.core.Platform
{
    /// <summary>
    /// 一帧画面的租约：持有期间 FrameHub 不会释放这张 Mat。
    /// 使用方必须 Dispose（建议 `using FrameLease lease = ...`），且**不得**自己 Dispose Image。
    /// </summary>
    public readonly struct FrameLease : IDisposable
    {
        private readonly Action? _release;

        public FrameLease(Mat image, IntPtr hwnd, long sequence, long timestampMs, Action? release)
        {
            Image = image;
            Hwnd = hwnd;
            Sequence = sequence;
            TimestampMs = timestampMs;
            _release = release;
        }

        public Mat Image { get; }
        public IntPtr Hwnd { get; }
        public long Sequence { get; }
        public long TimestampMs { get; }

        /// <summary>空租约：没有可用的新画面（窗口不可见 / 太旧 / hub 未启动）。</summary>
        public bool IsValid => Image != null && !Image.Empty();

        public void Dispose() => _release?.Invoke();
    }

    /// <summary>
    /// 画面来源：所有识别器统一从这里取帧，不再自己截图 / 自己判前台。
    /// 真实实现是 <see cref="FrameHub"/>；测试用内存实现。
    /// </summary>
    public interface IFrameProvider
    {
        /// <summary>取最近一帧；超过 maxAgeMs 视为过期返回空租约。</summary>
        FrameLease Acquire(int maxAgeMs);
    }
}
