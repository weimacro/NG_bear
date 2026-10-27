using System;
using System.Diagnostics;
using System.Drawing;

namespace NG_bear.core.Direction
{
    /// <summary>四方向 HUD 标签。Unknown 表示本帧没有识别到有效标签。</summary>
    public enum CompassLabel
    {
        Unknown = 0,
        North = 1,
        East = 2,
        South = 3,
        West = 4
    }

    public static class CompassLabelText
    {
        /// <summary>标签转中文（日志 / 调试用）</summary>
        public static string ToChinese(this CompassLabel label) => label switch
        {
            CompassLabel.North => "北",
            CompassLabel.East => "东",
            CompassLabel.South => "南",
            CompassLabel.West => "西",
            _ => "?"
        };

        /// <summary>OCR 字符转标签。只接受游戏实际使用的四个方向字。</summary>
        public static CompassLabel FromChar(char c) => c switch
        {
            '北' => CompassLabel.North,
            '东' or '東' => CompassLabel.East,
            '南' => CompassLabel.South,
            '西' => CompassLabel.West,
            _ => CompassLabel.Unknown
        };
    }

    /// <summary>
    /// 单调时钟。截图时间戳和 OCR 时间戳必须用同一个时间基准，
    /// 不能用 DateTime.Now（会被系统对时影响，导致延迟估计和区间传播出错）。
    /// </summary>
    public static class DirectionClock
    {
        private static readonly Stopwatch Watch = Stopwatch.StartNew();

        /// <summary>进程启动以来的毫秒数（单调递增）</summary>
        public static long NowMs => Watch.ElapsedMilliseconds;
    }

    /// <summary>
    /// 一次方向 HUD 观测结果。
    /// 输入：客户区顶部状态条的方向 ROI 截图；
    /// 输出：标签、置信度、截图完成时刻、OCR 完成时刻、标签包围盒、失败原因。
    /// CapturedAtMs 代表「画面采集完成」的时间，后续跨帧校准必须以它为准，
    /// 不能使用 OCR 完成时间，否则会把 OCR 耗时误算成镜头转动。
    /// </summary>
    public sealed class HudDirectionObservation
    {
        public bool IsFound { get; init; }
        public CompassLabel Label { get; init; } = CompassLabel.Unknown;

        /// <summary>
        /// 真实 OCR 置信度：由 PaddleLineRecognizer 的识别结果直接透传（0~1）。
        ///
        /// 它不是「识别成功」的布尔标记——识别是否成功由 IsFound 表示。
        /// 实测该值常在 0.99 以上；旧日志里出现的 conf=1 是因为当时把 float 按两位小数
        /// 格式化（0.9996 被舍入成 1），并非固定写死 1。现在日志改用四位小数输出。
        /// 阈值判断见 DirectionSettings.MinHudOcrConfidence。
        /// </summary>
        public float Confidence { get; init; }
        public string RawText { get; init; } = "";
        public long CapturedAtMs { get; init; }
        public long ObservedAtMs { get; init; }

        /// <summary>标签在客户区坐标系中的包围盒（调试 / 日志用）</summary>
        public Rectangle LabelBounds { get; init; }

        /// <summary>本次识别使用的客户区 ROI</summary>
        public Rectangle RoiBounds { get; init; }

        /// <summary>截图耗时（毫秒）</summary>
        public long CaptureMs { get; init; }

        /// <summary>OCR 耗时（毫秒）</summary>
        public long OcrMs { get; init; }

        /// <summary>识别失败原因（IsFound=false 时有效）</summary>
        public string FailReason { get; init; } = "";

        public static HudDirectionObservation Fail(
            string reason, long capturedAtMs, long observedAtMs,
            Rectangle roi = default, long captureMs = 0, long ocrMs = 0,
            string rawText = "", float confidence = 0f)
            => new()
            {
                IsFound = false,
                Label = CompassLabel.Unknown,
                CapturedAtMs = capturedAtMs,
                ObservedAtMs = observedAtMs,
                FailReason = reason,
                RoiBounds = roi,
                CaptureMs = captureMs,
                OcrMs = ocrMs,
                RawText = rawText,
                Confidence = confidence
            };
    }

    /// <summary>
    /// 一次「原始标签变化」：只描述 OCR 直接读到的标签从 A 变成 B，
    /// 不代表 B 已经是稳定状态。
    ///
    /// 为什么必须单独保留：
    ///   快速转向时可能依次读到 东 → 南 → 西，而防抖只确认了 东 → 西。
    ///   如果只记录确认后的状态，后续校准会误以为中间没有经过南，
    ///   把 180° 的转向当成一次相邻分界跨越，得出错误角度。
    ///   因此原始顺序、各自的采集时间、以及每次原始变化前后持续了多少观测都必须留痕。
    /// </summary>
    public sealed class HudRawChangeEvent
    {
        /// <summary>原始变化序号（从 1 开始，只增不减，便于对照日志顺序）</summary>
        public int Sequence { get; init; }

        public CompassLabel PreviousLabel { get; init; }
        public CompassLabel NewLabel { get; init; }

        /// <summary>旧标签最后一次被读到的观测</summary>
        public HudDirectionObservation PreviousObserved { get; init; } = null!;

        /// <summary>新标签第一次被读到的观测</summary>
        public HudDirectionObservation FirstNew { get; init; } = null!;

        /// <summary>旧的原始标签在离开前被连续读到的次数（1 表示只出现了一次）</summary>
        public int PreviousObservationCount { get; init; }

        /// <summary>离开旧标签时，它是否已经是稳定状态（false 表示只算短暂观测）</summary>
        public bool PreviousWasStable { get; init; }

        /// <summary>该原始变化是否落在一次已确认切换的中间（中间标签，未单独确认）</summary>
        public bool IsIntermediate { get; set; }

        /// <summary>旧标签最后一次采集到新标签第一次采集的时间差</summary>
        public long GapMs => FirstNew.CapturedAtMs - PreviousObserved.CapturedAtMs;
    }

    /// <summary>
    /// 被防抖丢弃的「待确认标签」记录。
    /// 丢弃不等于删除：必须能从日志看出曾经读到过哪个标签、持续多久、为什么没被确认。
    /// </summary>
    public sealed class HudPendingDiscard
    {
        public CompassLabel Label { get; init; }
        public HudDirectionObservation FirstObservation { get; init; } = null!;
        public HudDirectionObservation LastObservation { get; init; } = null!;

        /// <summary>该待确认标签被读到的次数（1 即短暂观测）</summary>
        public int ObservationCount { get; init; }

        /// <summary>丢弃原因：superseded / reverted / ocr_failures / timeout</summary>
        public string Reason { get; init; } = "";

        public long FirstCapturedAtMs => FirstObservation.CapturedAtMs;
        public long LastCapturedAtMs => LastObservation.CapturedAtMs;
    }

    /// <summary>
    /// 一次方向标签切换事件。
    ///
    /// 关键字段：
    ///   Previous      —— 最后一帧旧标签（时间代表旧标签最后一次被确认）
    ///   FirstNew      —— 第一帧新标签（时间代表新标签最早出现的画面）
    ///   OcrFailuresBetween —— 两帧之间 OCR 失败次数，用来评估「切换时刻是否被漏采」
    ///   RawChangesBetween —— 两帧之间的原始标签变化（含未被确认的中间标签）
    ///   VisualDeltaDegrees —— 两帧之间的视觉相对转角（第三轮起填充；本轮为 null）
    ///
    /// 注意：两帧之间的真实跨界时刻仍然未知，VisualDelta 只是用来把不确定范围缩到
    /// [分界线, 分界线+Δ]，不能把中点当成精确角度。
    /// </summary>
    public sealed class HudTransitionEvent
    {
        public HudTransitionEvent(
            HudDirectionObservation previous,
            HudDirectionObservation firstNew,
            int ocrFailuresBetween)
        {
            Previous = previous;
            FirstNew = firstNew;
            OcrFailuresBetween = ocrFailuresBetween;
        }

        public HudDirectionObservation Previous { get; }
        public HudDirectionObservation FirstNew { get; }
        public int OcrFailuresBetween { get; }

        /// <summary>
        /// 两帧之间发生的全部原始标签变化（按时间顺序，包含只出现一次的中间标签）。
        /// 由监控循环在确认切换后回填，稳定器本身只看到「观测序列」，不臆断内容。
        /// </summary>
        public IReadOnlyList<HudRawChangeEvent> RawChangesBetween { get; set; }
            = Array.Empty<HudRawChangeEvent>();

        /// <summary>两帧之间视觉估计出的相对转角（度，顺时针为正）。null 表示视觉不可用。</summary>
        public double? VisualDeltaDegrees { get; set; }

        /// <summary>上述视觉转角的自身不确定度（度）</summary>
        public double VisualUncertaintyDegrees { get; set; }

        /// <summary>两帧采集时间差（毫秒）</summary>
        public long GapMs => FirstNew.CapturedAtMs - Previous.CapturedAtMs;
    }
}
