using System;

namespace NG_bear.core.Map
{
    /// <summary>
    /// 坐标去重、传送判定与跳变二次确认（纯逻辑，无 IO / 无 UI）。
    ///
    /// 坐标 OCR 每 150ms 一次，但界面只关心「坐标有没有真的变」：
    /// 没变就不推 UI（否则 Dispatcher 被轨迹重建塞满）。
    ///
    /// 另外 OCR 偶尔会把数字读粘连，产生一次「跨几千格」的假坐标。以前这种单帧误读会直接把
    /// 地图和轨迹甩飞，所以对「距离超过 <see cref="TeleportDistance"/> 的跳变」加一帧确认：
    ///   - 第一帧可疑跳变先挂起，不推 UI；
    ///   - 下一帧落在新位置附近 → 认定真实传送，接受；
    ///   - 下一帧回到原位置附近 → 认定误读，丢弃。
    /// 代价是真实传送会晚 150ms 生效。
    /// </summary>
    public sealed class CoordinateChangeTracker
    {
        /// <summary>XYZ 三维距离超过它视为「可疑跳变」（真实传送 / OCR 误读）。</summary>
        public const int TeleportDistance = 50;

        private int _x = int.MinValue;
        private int _y = int.MinValue;
        private int _z = int.MinValue;
        private string _world = "";
        private int _worldNumber = int.MinValue;

        // 挂起中的可疑跳变：等下一帧确认是真实传送还是误读
        private CoordinateResult? _pending;

        /// <summary>上一次被记录成功的坐标（首次记录前为 null，用于传送日志）。</summary>
        public CoordinateResult? Previous { get; private set; }

        /// <summary>是否有挂起中的可疑跳变（调试 / 测试用）。</summary>
        public bool HasPendingJump => _pending != null;

        /// <summary>
        /// 记录一次识别结果。返回「坐标是否变化」（决定要不要推 UI）；
        /// teleport=true 表示经确认的传送（只用于日志）。
        /// </summary>
        public bool TryRecord(CoordinateResult coordinate, out bool teleport)
        {
            teleport = false;

            // 1. 上一帧有可疑跳变：先看这一帧落在哪边
            if (_pending != null)
            {
                CoordinateResult pending = _pending;
                _pending = null;

                bool sameWorldAsPending = string.Equals(coordinate.WorldName, pending.WorldName,
                    StringComparison.Ordinal);

                if (sameWorldAsPending && IsWithinDistance(coordinate, pending))
                {
                    // 连续两帧都在新位置：真实传送，接受（以最新一帧为准）
                    Commit(coordinate);
                    teleport = true;
                    return true;
                }

                // 回到旧位置附近：上一帧是误读，丢弃；继续按普通流程处理本帧
            }

            // 2. 世界名变化：换世界是合法的大变化，立即接受（不做跳变确认）
            if (!string.Equals(coordinate.WorldName, _world, StringComparison.Ordinal)
                && _x != int.MinValue)
            {
                Commit(coordinate);
                return true;
            }

            // 3. 同世界内的过大跳变：先挂起，等下一帧确认
            if (_x != int.MinValue && IsWithinDistance(coordinate, null) == false)
            {
                _pending = Copy(coordinate);
                return false;
            }

            // 4. 普通变化
            bool changed = coordinate.X != _x
                || coordinate.Y != _y
                || coordinate.Z != _z
                || coordinate.WorldNumber != _worldNumber
                || !string.Equals(coordinate.WorldName, _world, StringComparison.Ordinal);

            if (!changed) return false;

            Commit(coordinate);
            return true;
        }

        /// <summary>换窗口 / 重新启动识别时清空状态，保证第一帧能推给地图。</summary>
        public void Reset()
        {
            _x = int.MinValue;
            _y = int.MinValue;
            _z = int.MinValue;
            _world = "";
            _worldNumber = int.MinValue;
            _pending = null;
            Previous = null;
        }

        /// <summary>与当前已确认坐标的距离是否在阈值内（没有已确认坐标时视为在范围内）。</summary>
        private bool IsWithinDistance(CoordinateResult coordinate, CoordinateResult? target)
        {
            if (_x == int.MinValue && target == null) return true;

            int x = target?.X ?? _x;
            int y = target?.Y ?? _y;
            int z = target?.Z ?? _z;

            long dx = (long)coordinate.X - x;
            long dy = (long)coordinate.Y - y;
            long dz = (long)coordinate.Z - z;
            return dx * dx + dy * dy + dz * dz <= (long)TeleportDistance * TeleportDistance;
        }

        /// <summary>提交坐标：记录上一位置并更新当前值。</summary>
        private void Commit(CoordinateResult coordinate)
        {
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
        }

        private static CoordinateResult Copy(CoordinateResult source)
            => new()
            {
                IsFound = source.IsFound,
                X = source.X,
                Y = source.Y,
                Z = source.Z,
                WorldName = source.WorldName,
                WorldNumber = source.WorldNumber,
                RawText = source.RawText,
            };
    }
}
