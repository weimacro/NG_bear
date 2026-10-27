using System;

namespace NG_bear.core.Direction
{
    /// <summary>
    /// 方向估计专用的角度运算（纯函数，不依赖 WPF / OpenCV，可直接单元测试）。
    ///
    /// 全项目统一约定：北=0°、东=90°、南=180°、西=270°，顺时针为正，
    /// 所有对外角度归一化到 [0,360)。坐标差分、HUD 区间、视觉转角、校准和 UI
    /// 必须共用这一套实现，否则 0°/360° 附近必然出现跳变或多处定义不一致。
    /// </summary>
    public static class AngleMath
    {
        /// <summary>把任意角度归一化到 [0,360)。NaN / Infinity 视为 0。</summary>
        public static double Normalize360(double deg)
        {
            if (double.IsNaN(deg) || double.IsInfinity(deg)) return 0.0;

            double result = deg % 360.0;
            if (result < 0.0) result += 360.0;

            // 处理 -0.0 和刚好 360 的情况
            if (result >= 360.0 || result == 0.0) return 0.0;
            return result;
        }

        /// <summary>
        /// 从 from 转到 to 的最短有符号角差，范围 [-180,180)。
        /// 正数表示顺时针（角度增大）。180° 正反向都归到 -180，保证结果唯一。
        /// </summary>
        public static double ShortestDelta(double from, double to)
        {
            double delta = Normalize360(to - from);
            if (delta >= 180.0) delta -= 360.0;
            return delta;
        }

        /// <summary>在角度上叠加增量并归一化。</summary>
        public static double Add(double angle, double delta) => Normalize360(angle + delta);

        /// <summary>沿最短路径插值（用于 UI 平滑）。t=0 返回 from，t=1 返回 to。</summary>
        public static double Lerp(double from, double to, double t)
        {
            double clamped = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
            return Normalize360(from + ShortestDelta(from, to) * clamped);
        }

        public static double ToRadians(double deg) => deg * Math.PI / 180.0;

        public static double ToDegrees(double rad) => rad * 180.0 / Math.PI;
    }
}
