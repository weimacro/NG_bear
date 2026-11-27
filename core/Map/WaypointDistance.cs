namespace NG_bear.core.Map
{
    /// <summary>
    /// 标点距离计算：HUD 列表排序与距离文本共用，避免各写一份。
    /// 距离用平面 XY 计算（Z 是高度，不影响「走多远」）。
    /// </summary>
    public static class WaypointDistance
    {
        /// <summary>平方距离：只用于排序，开方没必要</summary>
        public static double SquaredTo(int x, int y, int playerX, int playerY)
        {
            double dx = x - playerX;
            double dy = y - playerY;
            return dx * dx + dy * dy;
        }

        /// <summary>展示用距离文本，例如「128 格」</summary>
        public static string Format(int x, int y, int playerX, int playerY)
        {
            return $"{System.Math.Round(System.Math.Sqrt(SquaredTo(x, y, playerX, playerY))):0} 格";
        }

        /// <summary>目标相对玩家的世界方位，例如「东北 45°」；0° 为 +Y，顺时针增大</summary>
        public static string FormatBearing(int x, int y, int playerX, int playerY)
        {
            double dx = x - playerX;
            double dy = y - playerY;
            if (System.Math.Abs(dx) < 0.5 && System.Math.Abs(dy) < 0.5)
                return "—";

            double bearing = System.Math.Atan2(dx, dy) * 180 / System.Math.PI;
            if (bearing < 0) bearing += 360;

            string[] directions = { "北", "东北", "东", "东南", "南", "西南", "西", "西北" };
            int index = (int)System.Math.Round(bearing / 45) % 8;
            return $"{directions[index]} {bearing:0}°";
        }
    }
}
