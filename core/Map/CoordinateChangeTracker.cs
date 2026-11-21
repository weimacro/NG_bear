using System;

namespace NG_bear.core.Map
{
    /// <summary>
    /// 坐标去重与传送判定（纯逻辑，无 IO / 无 UI）。
    ///
    /// 坐标 OCR 每 150ms 一次，但界面只关心「坐标有没有真的变」：
    /// 没变就不推 UI（否则 Dispatcher 被轨迹重建塞满），三维距离跳变过大则记一次传送。
    /// 抽成纯类后可以直接单测，不再埋在 HudManager 的识别循环里。
    /// </summary>
    public sealed class CoordinateChangeTracker
    {
        /// <summary>XYZ 三维距离超过它视为传送（轨迹断开由 MapViewModel 自己处理）。</summary>
        public const int TeleportDistance = 50;

        private int _x = int.MinValue;
        private int _y = int.MinValue;
        private int _z = int.MinValue;
        private string _world = "";
        private int _worldNumber = int.MinValue;

        /// <summary>上一次被记录成功的坐标（首次记录前为 null，用于传送日志）。</summary>
        public CoordinateResult? Previous { get; private set; }

        /// <summary>
        /// 记录一次识别结果。返回「坐标是否变化」（决定要不要推 UI）；
        /// teleport=true 表示与上一次相比是跨格传送（只用于日志）。
        /// </summary>
        public bool TryRecord(CoordinateResult coordinate, out bool teleport)
        {
            teleport = false;

            bool sameWorld = !string.IsNullOrEmpty(coordinate.WorldName)
                && string.Equals(coordinate.WorldName, _world, StringComparison.Ordinal);

            if (sameWorld && _x != int.MinValue)
            {
                long dx = (long)coordinate.X - _x;
                long dy = (long)coordinate.Y - _y;
                long dz = (long)coordinate.Z - _z;
                teleport = dx * dx + dy * dy + dz * dz > (long)TeleportDistance * TeleportDistance;
            }

            bool changed = coordinate.X != _x
                || coordinate.Y != _y
                || coordinate.Z != _z
                || coordinate.WorldNumber != _worldNumber
                || !string.Equals(coordinate.WorldName, _world, StringComparison.Ordinal);

            if (!changed) return false;

            if (_x != int.MinValue)
            {
                Previous = new CoordinateResult
                {
                    X = _x,
                    Y = _y,
                    Z = _z,
                    WorldName = _world,
                    WorldNumber = _worldNumber,
                };
            }

            _x = coordinate.X;
            _y = coordinate.Y;
            _z = coordinate.Z;
            _world = coordinate.WorldName;
            _worldNumber = coordinate.WorldNumber;
            return true;
        }

        /// <summary>换窗口 / 重新启动识别时清空去重状态，保证第一帧能推给地图。</summary>
        public void Reset()
        {
            _x = int.MinValue;
            _y = int.MinValue;
            _z = int.MinValue;
            _world = "";
            _worldNumber = int.MinValue;
            Previous = null;
        }
    }
}
