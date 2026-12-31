using System;

namespace NG_bear.core.Map
{
    /// <summary>某一时刻识别到的玩家坐标快照（来自 CoordinatePollingService）。</summary>
    public sealed class PlayerCoordinateSnapshot
    {
        public string World { get; init; } = "";
        public int X { get; init; }
        public int Y { get; init; }
        public int Z { get; init; }
        public long TickMs { get; init; }
    }

    /// <summary>
    /// 玩家坐标共享缓存：CoordinatePollingService 识别到坐标后写入，物品识别等只读消费者按新鲜度取用。
    /// 仅作辅助证据（例如箱子身份匹配的远距离排除），拿不到或过期都返回 null，不伪造数据。
    /// </summary>
    public sealed class PlayerCoordinateCache
    {
        private volatile PlayerCoordinateSnapshot? _latest;

        public void Update(string world, int x, int y, int z)
        {
            _latest = new PlayerCoordinateSnapshot
            {
                World = world ?? "",
                X = x,
                Y = y,
                Z = z,
                TickMs = Environment.TickCount64,
            };
        }

        public PlayerCoordinateSnapshot? GetFresh(int maxAgeMs)
        {
            PlayerCoordinateSnapshot? snapshot = _latest;
            if (snapshot == null) return null;
            if (Environment.TickCount64 - snapshot.TickMs > maxAgeMs) return null;
            return snapshot;
        }

        public void Clear() => _latest = null;
    }
}
