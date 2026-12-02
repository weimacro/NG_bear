using OpenCvSharp;
using System;
using System.Drawing;

namespace NG_bear.core.StateMachine
{
    /// <summary>长线能够确定的游戏状态。没有命中任何状态模板时为 Unknown。</summary>
    public enum GameState
    {
        Unknown = 0,
        Login,
        InWorld,
    }

    /// <summary>由当前状态决定是否允许执行的功能。</summary>
    public enum GameCapability
    {
        Coordinates = 0,
    }

    /// <summary>模板匹配的尺度策略。</summary>
    public enum TemplateScaleMode
    {
        /// <summary>固定按参考尺寸 1.0 匹配（默认，行为不变）。</summary>
        Fixed = 0,

        /// <summary>按运行时尺度缩放模板后匹配，适合较大的按钮 / 面板。</summary>
        Runtime = 1,

        /// <summary>把 ROI 放大回参考空间匹配，适合小图标，避免缩放模板损失特征。</summary>
        Normalized = 2,
    }

    /// <summary>
    /// 一个待识别模板。Id 同时作为当前状态内部细节的标识；
    /// ROI 使用相对客户区的比例坐标，null 表示全帧。
    /// </summary>
    public sealed class StateTemplate
    {
        public StateTemplate(string id, Mat image, RectangleF? roi = null, double threshold = 0.8,
            TemplateScaleMode scaleMode = TemplateScaleMode.Fixed)
        {
            Id = id;
            Image = image;
            Roi = roi;
            Threshold = threshold;
            ScaleMode = scaleMode;
        }

        public string Id { get; }
        public Mat Image { get; }
        public RectangleF? Roi { get; }
        public double Threshold { get; }
        public TemplateScaleMode ScaleMode { get; }
    }

    /// <summary>
    /// 纯像素探针：不依赖模板图，在固定比例 ROI 内统计亮像素占比。
    /// 给 fps/ping 这类尺寸很小、背景随场景变化的常驻文字用，比小模板匹配稳定。
    /// </summary>
    public sealed class StatePixelProbe
    {
        public StatePixelProbe(string id, RectangleF roi, double minBrightRatio = 0.03, double brightness = 190)
        {
            Id = id;
            Roi = roi;
            MinBrightRatio = minBrightRatio;
            Brightness = brightness;
        }

        public string Id { get; }
        public RectangleF Roi { get; }
        public double MinBrightRatio { get; }
        public double Brightness { get; }
    }

    /// <summary>
    /// 单一状态定义：长线模板用于确定状态，短线模板只在该状态确定后运行。
    /// 状态归属和能力都属于配置，不再拆成主 / 副识别器两套类型。
    /// </summary>
    public sealed class StateDefinition
    {
        private readonly HashSet<GameCapability> _capabilities;

        public StateDefinition(
            GameState state,
            IEnumerable<StateTemplate> longLine,
            IEnumerable<StateTemplate> shortLine,
            params GameCapability[] capabilities)
        {
            State = state;
            LongLine = longLine.ToArray();
            ShortLine = shortLine.ToArray();
            _capabilities = capabilities.ToHashSet();
        }

        public GameState State { get; }
        public IReadOnlyList<StateTemplate> LongLine { get; }
        public IReadOnlyList<StateTemplate> ShortLine { get; }

        /// <summary>长线像素探针：命中即作为该状态的证据，不依赖模板文件。</summary>
        public IReadOnlyList<StatePixelProbe> LongLinePixels { get; init; } = Array.Empty<StatePixelProbe>();

        public bool Allows(GameCapability capability) => _capabilities.Contains(capability);
    }
}
