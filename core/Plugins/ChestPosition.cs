using System;
using System.Collections.Generic;
using System.Threading;

namespace NG_bear.core.Plugins
{
    /// <summary>插件推送给主程序的当前打开的储物箱位置样本（与玩家坐标一致：X/Y 为平面，Z 为高度）。</summary>
    public readonly record struct ChestPositionSample(
        int ProcessId,
        int X,
        int Y,
        int Z,
        long TimestampMs);

    /// <summary>
    /// 可选「箱子位置」插件契约：插件主动把当前打开的储物箱坐标推入主程序。
    /// 主程序不读取插件内部参数，也不接触游戏内存。
    /// </summary>
    public interface IChestPositionPlugin
    {
        event Action<ChestPositionSample>? ChestPositionUpdated;
    }

    /// <summary>
    /// 插件箱子位置汇聚点：插件推送 → 这里保存最新样本 → 仓库识别按新鲜度消费。
    /// 超过有效期自动视为无效，避免插件停掉后仍拿旧位置给箱子编号。
    /// </summary>
    public sealed class ChestPositionService
    {
        private const long FreshnessMs = 3000;

        private readonly object _sync = new();
        private readonly Dictionary<int, ChestPositionSample> _samples = new();
        private readonly HashSet<int> _sources = new();

        /// <summary>箱子位置插件已启用：允许识别服务在打开箱子的瞬间短暂等待首个坐标样本。</summary>
        public void RegisterSource(int processId)
        {
            if (processId <= 0) return;
            lock (_sync) _sources.Add(processId);
        }

        public void UnregisterSource(int processId)
        {
            if (processId <= 0) return;
            lock (_sync)
            {
                _sources.Remove(processId);
                Monitor.PulseAll(_sync);
            }
        }

        /// <summary>是否有已启用并注入成功的箱子位置插件；没有时仓库系统停用，纯视觉模式走物品追踪。</summary>
        public bool HasActiveSource
        {
            get
            {
                lock (_sync) return _sources.Count > 0;
            }
        }

        public void Publish(ChestPositionSample sample)
        {
            if (sample.ProcessId <= 0 || sample.TimestampMs <= 0) return;

            lock (_sync)
            {
                if (_samples.TryGetValue(sample.ProcessId, out ChestPositionSample previous) &&
                    previous == sample)
                {
                    return;
                }

                _samples[sample.ProcessId] = sample;
                Monitor.PulseAll(_sync);
            }
        }

        public bool TryGet(int processId, long nowMs, out ChestPositionSample sample)
        {
            lock (_sync)
            {
                if (_samples.TryGetValue(processId, out sample) && IsFresh(sample, nowMs))
                    return true;
            }

            sample = default;
            return false;
        }

        public bool TryGetLatest(long nowMs, out ChestPositionSample sample)
        {
            lock (_sync)
            {
                sample = default;
                bool found = false;
                foreach (ChestPositionSample candidate in _samples.Values)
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

        /// <summary>
        /// 等待一个新鲜样本：仅在箱子位置插件已启用时等待；没有插件时立即返回 false，不拖慢纯视觉链路。
        /// </summary>
        public bool WaitForLatest(long nowMs, int timeoutMs, out ChestPositionSample sample)
        {
            if (TryGetLatest(nowMs, out sample)) return true;

            lock (_sync)
            {
                if (_sources.Count == 0)
                {
                    sample = default;
                    return false;
                }

                long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
                while (true)
                {
                    long now = Environment.TickCount64;
                    if (TryGetLatest(now, out sample)) return true;
                    if (_sources.Count == 0)
                    {
                        sample = default;
                        return false;
                    }
                    int remaining = (int)(deadline - now);
                    if (remaining <= 0)
                    {
                        sample = default;
                        return false;
                    }
                    Monitor.Wait(_sync, Math.Min(remaining, 50));
                }
            }
        }

        public void Clear(int processId)
        {
            lock (_sync)
            {
                _samples.Remove(processId);
                Monitor.PulseAll(_sync);
            }
        }

        public void ClearAll()
        {
            lock (_sync)
            {
                _samples.Clear();
                Monitor.PulseAll(_sync);
            }
        }

        /// <summary>清掉最新的一份箱子坐标：储物箱界面关闭时调用，避免旧箱子的坐标被下一次开箱复用。</summary>
        public void ClearLatest()
        {
            lock (_sync)
            {
                int latestPid = 0;
                long latestTimestamp = long.MinValue;
                foreach (KeyValuePair<int, ChestPositionSample> pair in _samples)
                {
                    if (pair.Value.TimestampMs > latestTimestamp)
                    {
                        latestTimestamp = pair.Value.TimestampMs;
                        latestPid = pair.Key;
                    }
                }
                if (latestPid != 0)
                {
                    _samples.Remove(latestPid);
                    Monitor.PulseAll(_sync);
                }
            }
        }

        private static bool IsFresh(ChestPositionSample sample, long nowMs)
            => nowMs - sample.TimestampMs <= FreshnessMs
               && sample.TimestampMs - nowMs <= FreshnessMs;
    }
}
