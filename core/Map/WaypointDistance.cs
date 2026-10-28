namespace NG_bear.core.Map
{
    /// <summary>
    /// 标点距离计算：HUD 列表排序和「最近标点」预览共用，避免各写一份。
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
    }
}
