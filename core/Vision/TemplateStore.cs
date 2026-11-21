using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;

namespace NG_bear.core.Vision
{
    /// <summary>
    /// 模板图仓库：一个 PNG 只解码一次，所有识别器共享同一个只读 Mat。
    ///
    /// 以前同一批模板图会被解码两份（App 建 StateTemplate 一份、LoginScreenMonitor/ChatWindowMonitor
    /// 各自 ImRead 一份），阈值和尺寸完全独立，改一张图要改两处。
    /// 现在统一从路径取图；Mat 由本仓库持有和释放，使用方**不得** Dispose。
    /// </summary>
    public sealed class TemplateStore : IDisposable
    {
        private readonly Dictionary<string, Mat> _images = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new();
        private bool _disposed;

        /// <summary>按路径取模板；文件缺失/解码失败直接抛异常（启动期 fail fast）。</summary>
        public Mat Get(string path)
        {
            string key = Path.GetFullPath(path);

            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_images.TryGetValue(key, out Mat? cached)) return cached;

                Mat image = Cv2.ImRead(key);
                if (image.Empty())
                {
                    image.Dispose();
                    throw new InvalidOperationException($"模板图加载失败：{key}");
                }

                _images[key] = image;
                return image;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;

                foreach (Mat image in _images.Values)
                    image.Dispose();
                _images.Clear();
            }
        }
    }
}
