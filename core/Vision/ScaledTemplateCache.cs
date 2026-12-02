using OpenCvSharp;
using System;
using System.Collections.Generic;

namespace NG_bear.core.Vision
{
    /// <summary>
    /// 缩放模板缓存：同一模板在同一个有效尺度下只缩放一次。
    ///
    /// 缓存拥有缩放后的 Mat，调用方**不得 Dispose**；返回的 Mat 只在当前识别循环内使用。
    /// 当前由 ChatWindowMonitor / FishingModeRecognizer 各自持有（单线程识别循环），
    /// 字典访问加锁保证并发安全；容量超限时整体清空并释放，避免窗口拖动导致无限增长。
    /// 归一化 ROI 策略不缩放模板，因此不经过本缓存。
    /// </summary>
    public sealed class ScaledTemplateCache : IDisposable
    {
        public const int DefaultMaxEntries = 64;
        private const int ScaleDecimals = 3;

        private readonly Dictionary<Key, Mat> _entries = new();
        private readonly object _lock = new();
        private readonly int _maxEntries;
        private bool _disposed;

        public ScaledTemplateCache(int maxEntries = DefaultMaxEntries)
        {
            if (maxEntries <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxEntries));

            _maxEntries = maxEntries;
        }

        /// <summary>当前缓存的缩放模板数量（测试与诊断用）。</summary>
        public int Count
        {
            get { lock (_lock) return _entries.Count; }
        }

        /// <summary>尺度归一化到三位小数，避免浮点抖动创建重复缓存。</summary>
        public static double NormalizeScale(double scale)
            => Math.Round(scale, ScaleDecimals, MidpointRounding.AwayFromZero);

        /// <summary>
        /// 取指定尺度的模板；1.0 直接返回原模板（不缓存）。
        /// 返回的 Mat 由缓存持有，调用方不得 Dispose。
        /// </summary>
        public Mat GetScaled(Mat template, double scale)
        {
            ArgumentNullException.ThrowIfNull(template);
            if (scale <= 0)
                throw new ArgumentOutOfRangeException(nameof(scale));
            if (template.Empty())
                throw new ArgumentException("模板为空", nameof(template));

            double normalized = NormalizeScale(scale);
            if (Math.Abs(normalized - 1.0) < 1e-9)
                return template;

            var key = new Key(template.Data, template.Width, template.Height, normalized);

            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_entries.TryGetValue(key, out Mat? cached))
                    return cached;

                var size = new OpenCvSharp.Size(
                    Math.Max(1, (int)Math.Round(template.Width * normalized)),
                    Math.Max(1, (int)Math.Round(template.Height * normalized)));

                var scaled = new Mat();
                Cv2.Resize(template, scaled, size, 0, 0, InterpolationFlags.Linear);

                if (_entries.Count >= _maxEntries)
                    ClearLocked();

                _entries[key] = scaled;
                return scaled;
            }
        }

        private void ClearLocked()
        {
            foreach (Mat mat in _entries.Values)
                mat.Dispose();
            _entries.Clear();
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                ClearLocked();
            }
        }

        private readonly record struct Key(IntPtr Data, int Width, int Height, double Scale);
    }
}
