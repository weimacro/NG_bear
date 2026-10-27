namespace NG_bear.core.Direction
{
    /// <summary>
    /// 四方向 HUD 标签的角度中心（北 0°、东 90°、南 180°、西 270°）。
    ///
    /// 只用来做两件基础事情：
    ///   1. 判断两个标签是否相邻（标定需要「相邻标签 = 90°」）；
    ///   2. 由标签顺序推出应有的位移符号。
    ///
    /// 注意：标签本身只是粗粒度观测（约 90° 区间），不能直接当精确角度使用。
    /// 标签切换与真实镜头转角的对应关系尚未实机标定。
    /// </summary>
    public sealed class HudSectorMap
    {
        private readonly double _boundaryOffsetDeg;

        public HudSectorMap(double boundaryOffsetDeg = DirectionSettings.SectorBoundaryOffsetDeg)
        {
            _boundaryOffsetDeg = boundaryOffsetDeg;
        }

        /// <summary>
        /// 某个标签区间的中心角。以分界线偏移为基准：
        /// 东/南/西/北 的中心分别在 offset+45/135/225/315。
        /// </summary>
        public double CenterOf(CompassLabel label)
        {
            double center = label switch
            {
                CompassLabel.East => _boundaryOffsetDeg + 45.0,
                CompassLabel.South => _boundaryOffsetDeg + 135.0,
                CompassLabel.West => _boundaryOffsetDeg + 225.0,
                CompassLabel.North => _boundaryOffsetDeg + 315.0,
                _ => _boundaryOffsetDeg + 315.0
            };

            return AngleMath.Normalize360(center);
        }
    }
}
