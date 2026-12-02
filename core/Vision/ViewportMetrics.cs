using OpenCvSharp;

namespace NG_bear.core.Vision
{
    /// <summary>
    /// 当前捕获帧的客户区尺度快照。识别器只从这里取尺度，不自行计算。
    ///
    /// 参考尺寸是模板采集时的客户区，不是显示器分辨率；输入必须是实际截图帧的宽高。
    /// PrimaryScale 使用较小比例并夹到支持范围，但原始 ScaleX/ScaleY 与 RawPrimaryScale
    /// 始终保留，异常值不会被 clamp 掩盖。
    /// </summary>
    public readonly record struct ViewportMetrics(int ClientWidth, int ClientHeight)
    {
        public const int ReferenceWidth = 1904;
        public const int ReferenceHeight = 1067;

        public const double MinSupportedScale = 0.50;
        public const double MaxSupportedScale = 2.50;

        /// <summary>当前客户区宽度 / 参考宽度（原始值，不夹取）。</summary>
        public double ScaleX => ClientWidth / (double)ReferenceWidth;

        /// <summary>当前客户区高度 / 参考高度（原始值，不夹取）。</summary>
        public double ScaleY => ClientHeight / (double)ReferenceHeight;

        /// <summary>未夹取的较小比例，用于诊断异常尺度。</summary>
        public double RawPrimaryScale => Math.Min(ScaleX, ScaleY);

        /// <summary>实际用于模板缩放的主尺度：较小比例，夹到 [0.50, 2.50]。</summary>
        public double PrimaryScale
            => Math.Clamp(RawPrimaryScale, MinSupportedScale, MaxSupportedScale);

        /// <summary>原始较小比例是否超出支持范围；为 true 时不得静默忽略。</summary>
        public bool IsClamped
            => RawPrimaryScale < MinSupportedScale || RawPrimaryScale > MaxSupportedScale;

        /// <summary>X/Y 比例相对偏差，用于识别非等比缩放或异常裁剪。</summary>
        public double AspectDeviation
            => Math.Abs(ScaleX - ScaleY) / Math.Max(1e-9, Math.Min(ScaleX, ScaleY));

        /// <summary>X/Y 比例偏差超过 1%：只告警，不强行拉伸模板。</summary>
        public bool IsAspectMismatch => AspectDeviation > 0.01;

        /// <summary>需要告警的尺度异常：超出支持范围或 X/Y 明显不一致。</summary>
        public bool IsSuspect => IsClamped || IsAspectMismatch;

        /// <summary>启动日志用的参考尺寸说明（不读取显示器分辨率）。</summary>
        public static string ReferenceDescription
            => $"参考画面：{ReferenceWidth}x{ReferenceHeight}";

        /// <summary>从实际捕获帧创建尺度快照。</summary>
        public static ViewportMetrics FromFrame(Mat frame)
        {
            ArgumentNullException.ThrowIfNull(frame);
            return new ViewportMetrics(frame.Width, frame.Height);
        }

        /// <summary>诊断字符串：保留客户端尺寸、原始比例、夹取后比例与异常标记。</summary>
        public string Describe()
            => $"client={ClientWidth}x{ClientHeight} scaleX={ScaleX:0.0000} scaleY={ScaleY:0.0000} " +
               $"raw={RawPrimaryScale:0.0000} primary={PrimaryScale:0.0000} " +
               $"aspect={AspectDeviation:0.0000} clamped={IsClamped} suspect={IsSuspect}";
    }
}
