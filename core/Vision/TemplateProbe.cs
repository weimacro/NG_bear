using NG_bear.core.Recognition;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using Rect = OpenCvSharp.Rect;

namespace NG_bear.core.Vision
{
    /// <summary>
    /// 一次模板探测的配置。ROI 是相对客户区的比例；Scales 为空表示只用原尺寸。
    /// </summary>
    public sealed class TemplateProbeConfig
    {
        /// <summary>模板图。所有权在 TemplateStore，探测器不释放。</summary>
        public required Mat Image { get; init; }

        /// <summary>相对客户区的搜索比例；null 表示全帧。</summary>
        public RectangleF? Roi { get; init; }

        public double Threshold { get; init; } = 0.8;

        /// <summary>多尺度候选（1.0 表示原尺寸，可省略）。用于分辨率 / UI 缩放变化。</summary>
        public IReadOnlyList<double> Scales { get; init; } = Array.Empty<double>();

        /// <summary>
        /// 命中后把搜索范围收敛到命中位置附近的倍数（0 = 不收敛）。
        /// 登录界面识别用它把「首帧全图定位、之后局部跟踪」的写法变成配置。
        /// </summary>
        public double AdaptiveSearchScale { get; init; }

        /// <summary>局部窗口连续未命中多少次后作废、回到全图重定位。</summary>
        public int AdaptiveResetMisses { get; init; } = 3;

        /// <summary>连续命中多少帧才把结论置为 true（默认 1 = 不去抖）。</summary>
        public int ConfirmHitFrames { get; init; } = 1;

        /// <summary>连续未命中多少帧才把结论置为 false。</summary>
        public int ConfirmMissFrames { get; init; } = 1;
    }

    /// <summary>
    /// 有状态的模板探测器：把「模板匹配 + ROI + 多尺度 + 局部跟踪 + 连续帧去抖」收成一份实现。
    ///
    /// 这是识别层唯一的「判定器」。新功能需要判断某个界面/图标在不在时，构造一个 Probe，
    /// 每帧调一次 <see cref="Tick"/>，读 <see cref="IsHit"/>，不要自己再写 Cv2.MatchTemplate 与去抖计数。
    /// 线程约定：一个 Probe 只在一个识别线程里使用。
    /// </summary>
    public sealed class TemplateProbe : IDisposable
    {
        private const int MinSearchSize = 32;

        private readonly TemplateProbeConfig _config;
        private readonly Dictionary<double, Mat> _scaledImages = new();

        private Rectangle? _searchWindow;
        private int _searchMisses;
        private int _hitTicks;
        private int _missTicks;
        private bool _disposed;

        public TemplateProbe(TemplateProbeConfig config)
        {
            _config = config;
            Last = new MatchResult();
        }

        /// <summary>去抖后的稳定结论。</summary>
        public bool IsHit { get; private set; }

        /// <summary>最近一帧的最佳匹配结果；X/Y/Width/Height 已换算到客户区像素。</summary>
        public MatchResult Last { get; private set; }

        /// <summary>最近一帧命中矩形（客户区像素）；未命中时为 Empty。</summary>
        public Rectangle LastBounds { get; private set; } = Rectangle.Empty;

        /// <summary>
        /// 喂一帧并返回「稳定结论是否发生变化」（用于只在翻转时写日志 / 通知）。
        /// </summary>
        public bool Tick(Mat frame, ITemplateMatcher matcher)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (frame.Empty()) return false;

            MatchResult best = new() { Confidence = double.MinValue };
            Rectangle bestBounds = Rectangle.Empty;

            foreach (double scale in EnumerateScales())
            {
                Mat template = GetTemplate(scale);
                MatchResult match = FindBest(frame, template, matcher, out Rectangle bounds);
                if (match.Confidence > best.Confidence)
                {
                    best = match;
                    bestBounds = bounds;
                }
            }

            Last = best;
            LastBounds = best.IsFound ? bestBounds : Rectangle.Empty;

            bool rawHit = best.IsFound && best.Confidence >= _config.Threshold;
            UpdateSearchWindow(rawHit, bestBounds, frame);

            bool previous = IsHit;
            if (rawHit)
            {
                _hitTicks++;
                _missTicks = 0;
            }
            else
            {
                _missTicks++;
                _hitTicks = 0;
            }

            if (!IsHit && _hitTicks >= Math.Max(1, _config.ConfirmHitFrames))
                IsHit = true;
            else if (IsHit && _missTicks >= Math.Max(1, _config.ConfirmMissFrames))
                IsHit = false;

            return previous != IsHit;
        }

        public void Reset()
        {
            IsHit = false;
            Last = new MatchResult();
            LastBounds = Rectangle.Empty;
            _searchWindow = null;
            _searchMisses = 0;
            _hitTicks = 0;
            _missTicks = 0;
        }

        private IEnumerable<double> EnumerateScales()
        {
            if (_config.Scales.Count == 0)
            {
                yield return 1.0;
                yield break;
            }

            foreach (double scale in _config.Scales)
                yield return scale;
        }

        private Mat GetTemplate(double scale)
        {
            if (Math.Abs(scale - 1.0) < 1e-6) return _config.Image;

            if (_scaledImages.TryGetValue(scale, out Mat? cached)) return cached;

            var size = new OpenCvSharp.Size(
                Math.Max(1, (int)Math.Round(_config.Image.Width * scale)),
                Math.Max(1, (int)Math.Round(_config.Image.Height * scale)));
            var resized = new Mat();
            Cv2.Resize(_config.Image, resized, size, 0, 0, InterpolationFlags.Linear);
            _scaledImages[scale] = resized;
            return resized;
        }

        /// <summary>搜索范围优先级：局部跟踪窗口 → 配置 ROI → 全帧。</summary>
        private MatchResult FindBest(Mat frame, Mat template, ITemplateMatcher matcher, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;

            Rectangle search = ResolveSearchRect(frame, template);
            if (search.Width < template.Width || search.Height < template.Height)
                return new MatchResult();

            using var roi = new Mat(frame, new Rect(search.X, search.Y, search.Width, search.Height));
            MatchResult match = matcher.Find(roi, template, _config.Threshold);

            // 对外统一为客户区像素坐标：局部匹配结果补上搜索窗口偏移
            match.X += search.X;
            match.Y += search.Y;
            if (match.Width <= 0) match.Width = template.Width;
            if (match.Height <= 0) match.Height = template.Height;

            if (!match.IsFound) return match;

            bounds = match.Bounds;
            return match;
        }

        private Rectangle ResolveSearchRect(Mat frame, Mat template)
        {
            if (_searchWindow.HasValue)
                return ClampToFrame(frame, _searchWindow.Value, template);

            if (_config.Roi is RectangleF roi)
            {
                int x = Math.Clamp((int)(frame.Width * roi.X), 0, frame.Width);
                int y = Math.Clamp((int)(frame.Height * roi.Y), 0, frame.Height);
                int width = Math.Clamp((int)(frame.Width * roi.Width), 0, frame.Width - x);
                int height = Math.Clamp((int)(frame.Height * roi.Height), 0, frame.Height - y);
                if (width <= 0 || height <= 0) return Rectangle.Empty;

                return ClampToFrame(frame, new Rectangle(x, y, width, height), template);
            }

            return new Rectangle(0, 0, frame.Width, frame.Height);
        }

        private void UpdateSearchWindow(bool hit, Rectangle bounds, Mat frame)
        {
            if (_config.AdaptiveSearchScale <= 0)
                return;

            if (hit && bounds != Rectangle.Empty)
            {
                _searchMisses = 0;
                _searchWindow = BuildSearchWindow(bounds, frame);
                return;
            }

            if (!_searchWindow.HasValue) return;

            _searchMisses++;
            if (_searchMisses >= Math.Max(1, _config.AdaptiveResetMisses))
            {
                _searchWindow = null;
                _searchMisses = 0;
            }
        }

        private Rectangle BuildSearchWindow(Rectangle hit, Mat frame)
        {
            int width = Math.Max((int)(hit.Width * _config.AdaptiveSearchScale), MinSearchSize);
            int height = Math.Max((int)(hit.Height * _config.AdaptiveSearchScale), MinSearchSize);
            int x = hit.X + hit.Width / 2 - width / 2;
            int y = hit.Y + hit.Height / 2 - height / 2;

            return ClampToFrame(frame, new Rectangle(x, y, width, height), _config.Image);
        }

        private static Rectangle ClampToFrame(Mat frame, Rectangle rect, Mat template)
        {
            int width = Math.Clamp(rect.Width, template.Width, frame.Width);
            int height = Math.Clamp(rect.Height, template.Height, frame.Height);
            int x = Math.Clamp(rect.X, 0, Math.Max(0, frame.Width - width));
            int y = Math.Clamp(rect.Y, 0, Math.Max(0, frame.Height - height));

            return new Rectangle(x, y, width, height);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            foreach (Mat image in _scaledImages.Values)
                image.Dispose();
            _scaledImages.Clear();
        }
    }
}
