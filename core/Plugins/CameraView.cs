using System;
using System.Collections.Generic;

namespace NG_bear.core.Plugins
{
    /// <summary>插件推送给主程序的相机视角样本。</summary>
    public readonly record struct CameraViewSample(
        int ProcessId,
        double YawDegrees,
        double PitchDegrees,
        float PositionX,
        float PositionY,
        float PositionZ,
        long TimestampMs);

    /// <summary>
    /// 可选「相机视角」插件契约：插件主动把最新视角样本推入主程序。
    /// 主程序不读取插件内部参数，也不关心数据如何采集。
    /// </summary>
    public interface ICameraViewPlugin
    {
        event Action<CameraViewSample>? CameraViewUpdated;
    }

    /// <summary>
    /// 插件相机视角汇聚点：插件推送 → 这里保存最新样本 → 地图 HUD 订阅消费。
    /// 样本带采集时间戳，超过有效期自动视为无效，避免插件停掉后箭头卡在旧角度。
    /// </summary>
    public sealed class CameraViewService
    {
        private const long FreshnessMs = 3000;

        private readonly object _sync = new();
        private readonly Dictionary<int, CameraViewSample> _samples = new();

        /// <summary>任一样本发生变化（新数据 / 清除）时触发，可能来自后台线程。</summary>
        public event Action? Changed;

        public void Publish(CameraViewSample sample)
        {
            if (sample.ProcessId <= 0 || sample.TimestampMs <= 0) return;

            lock (_sync)
            {
                if (_samples.TryGetValue(sample.ProcessId, out CameraViewSample previous) &&
                    previous == sample)
                {
                    return;
                }

                _samples[sample.ProcessId] = sample;
            }

            Changed?.Invoke();
        }

        /// <summary>取指定游戏进程当前仍有效的视角样本。</summary>
        public bool TryGet(int processId, long nowMs, out CameraViewSample sample)
        {
            lock (_sync)
            {
                if (_samples.TryGetValue(processId, out sample) && IsFresh(sample, nowMs))
                    return true;
            }

            sample = default;
            return false;
        }

        /// <summary>没有匹配到前台进程时，退回最近一次有效样本（单开场景）。</summary>
        public bool TryGetLatest(long nowMs, out CameraViewSample sample)
        {
            lock (_sync)
            {
                sample = default;
                bool found = false;
                foreach (CameraViewSample candidate in _samples.Values)
                {
                    if (!IsFresh(candidate, nowMs)) continue;
                    if (!found || candidate.TimestampMs > sample.TimestampMs)
                    {
                        sample = candidate;
                        found = true;
                    }
                }
                return found;
            }
        }

        public void Clear(int processId)
        {
            bool changed;
            lock (_sync)
            {
                changed = _samples.Remove(processId);
            }

            if (changed) Changed?.Invoke();
        }

        public void ClearAll()
        {
            bool changed;
            lock (_sync)
            {
                changed = _samples.Count > 0;
                _samples.Clear();
            }

            if (changed) Changed?.Invoke();
        }

        private static bool IsFresh(CameraViewSample sample, long nowMs)
            => nowMs - sample.TimestampMs <= FreshnessMs
               && sample.TimestampMs - nowMs <= FreshnessMs;
    }
}
