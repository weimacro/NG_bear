using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;

namespace NG_bear.ViewModels
{
    // 用于 UI 渲染的标点（预留）
    public partial class MapWaypointDisplay : ObservableObject
    {
        [ObservableProperty] private double uiX;
        [ObservableProperty] private double uiY;
        public string Name { get; set; } = "";
    }

    public partial class MapViewModel : ObservableObject
    {
        // 地图总边界
        private const int MapMaxX = 9999;
        private const int MapMaxY = 9999;

        // 画布尺寸与视口范围 (2000x2000 范围映射到 400x400 的画布)
        private const double CanvasWidth = 400;
        private const double CanvasHeight = 400;
        private const double ViewWidth = 2000;
        private const double ViewHeight = 2000;

        private const double ScaleX = CanvasWidth / ViewWidth;
        private const double ScaleY = CanvasHeight / ViewHeight;

        // 轨迹点最大记录数
        private const int MaxPathPoints = 500;

        // XYZ 三维距离超过 50 视为传送：轨迹断开，旧轨迹清空，不画跨图的连线
        private const double TeleportDistance = 50;

        // 朝向计算窗口：最近 600ms 的移动向量，避免整数坐标取整导致箭头抖动
        private const int DirectionWindowMs = 600;
        private const int DirectionSampleLimit = 128;
        private const double MinDirectionDistance = 1.0;
        private const double DirectionSmoothing = 0.35;

        [ObservableProperty] private double playerUiX;
        [ObservableProperty] private double playerUiY;

        // 兼容字段：地图箭头读取它。
        // 它的值是「坐标差分得到的移动方向」，不代表镜头朝向。
        [ObservableProperty] private double facingAngle;

        // MovementAngle：角色实际移动方向，只由坐标差分得到。
        // 它与视觉相对旋转（Direction 模块）是两套独立数据，不能互相赋值。
        [ObservableProperty] private double movementAngle;

        [ObservableProperty] private string worldName = "";
        [ObservableProperty] private int worldNumber;

        // 底部文字显示用的原始坐标
        [ObservableProperty] private int playerX;
        [ObservableProperty] private int playerY;
        [ObservableProperty] private int playerZ;

        // 是否已经拿到过有效坐标：登录界面还没有地图数据，HUD 据此先不显示空地图
        [ObservableProperty] private bool hasData;

        // 供 Polyline 绑定的多段轨迹
        public ObservableCollection<PointCollection> UiPathSegments { get; } = new();
        public ObservableCollection<MapWaypointDisplay> WaypointsUi { get; } = new();

        // 视口左上角的世界坐标（用于轨迹和标点的坐标转换）
        public double ViewportLeftX { get; private set; }
        public double ViewportTopY { get; private set; }

        // 按世界隔离的原始轨迹点（带 Z，用于判断三维传送）
        private readonly Dictionary<string, List<PathPoint>> _worldPaths = new();
        private string _currentWorldKey = "";

        // 朝向采样：时间窗口内的原始坐标
        private readonly List<(double X, double Y, long Time)> _directionSamples = new();

        public void UpdateCoordinate(int x, int y, int z, string world, int worldNum)
        {
            // 世界编号 OCR 会抖（3 偶尔读成 0），不能拿它判断“换世界”；
            // 世界名为空说明这一帧没读出来，沿用上一个世界，避免频繁清空朝向采样
            string worldKey = string.IsNullOrEmpty(world) ? _currentWorldKey : world;
            bool sameWorld = worldKey == _currentWorldKey;

            WorldName = world;
            WorldNumber = worldNum;
            PlayerX = x;
            PlayerY = y;
            PlayerZ = z;
            HasData = true;
            _currentWorldKey = worldKey;

            if (!_worldPaths.TryGetValue(worldKey, out var path))
            {
                path = new List<PathPoint>();
                _worldPaths[worldKey] = path;
            }

            // 换世界后旧坐标没有参考意义，朝向采样直接清空
            if (!sameWorld)
                _directionSamples.Clear();

            // ===== 1. 传送判定：XYZ 三维距离 > 50 =====
            bool teleport = false;
            if (sameWorld && path.Count > 0)
            {
                PathPoint last = path[^1];
                double dx = x - last.X;
                double dy = y - last.Y;
                double dz = z - last.Z;
                teleport = dx * dx + dy * dy + dz * dz > TeleportDistance * TeleportDistance;
            }

            if (teleport)
            {
                // 传送后旧轨迹和旧方向都没有意义：清空，避免地图上留下跨图连线
                path.Clear();
                _directionSamples.Clear();
            }

            // ===== 2. 朝向计算：取最近 400ms 的位移向量，再做角度平滑 =====
            if (!teleport)
                UpdateFacing(x, y);

            // ===== 3. 轨迹记录 =====
            var newPoint = new PathPoint(x, y, z);
            if (path.Count == 0 ||
                path[^1].X != x || path[^1].Y != y || path[^1].Z != z)
            {
                path.Add(newPoint);
                if (path.Count > MaxPathPoints) path.RemoveAt(0);
            }

            // ===== 4. 视口边界锁定 =====
            double halfW = ViewWidth / 2;
            double halfH = ViewHeight / 2;
            double centerWorldX = Math.Clamp(x, halfW, MapMaxX - halfW);
            double centerWorldY = Math.Clamp(y, halfH, MapMaxY - halfH);

            ViewportLeftX = centerWorldX - halfW;
            ViewportTopY = centerWorldY - halfH;

            // 玩家在画布上的 UI 坐标 (Y 轴翻转：屏幕向下为正，游戏北向为正)
            PlayerUiX = (x - ViewportLeftX) * ScaleX;
            PlayerUiY = CanvasHeight - (y - ViewportTopY) * ScaleY;

            // ===== 5. 重建轨迹渲染段 =====
            RebuildUiPath(path);
        }

        private void UpdateFacing(int x, int y)
        {
            long now = Environment.TickCount64;
            _directionSamples.Add((x, y, now));
            _directionSamples.RemoveAll(s => now - s.Time > DirectionWindowMs);

            if (_directionSamples.Count > DirectionSampleLimit)
                _directionSamples.RemoveRange(0, _directionSamples.Count - DirectionSampleLimit);

            if (_directionSamples.Count < 2) return;

            var oldest = _directionSamples[0];
            double dx = x - oldest.X;
            double dy = y - oldest.Y;

            // 移动距离太小时不更新朝向，避免原地微小抖动让箭头乱转
            if (dx * dx + dy * dy < MinDirectionDistance * MinDirectionDistance)
                return;

            double target = Math.Atan2(dx, dy) * (180.0 / Math.PI);
            if (target < 0) target += 360;

            // 移动方向单独保存：它只描述角色怎么走，不代表镜头朝哪看。
            double smoothed = SmoothAngle(MovementAngle, target, DirectionSmoothing);
            MovementAngle = smoothed;

            // 兼容：地图箭头读取移动方向；相对视角旋转由方向模块独立提供。
            FacingAngle = smoothed;
        }

        private static double SmoothAngle(double current, double target, double factor)
        {
            double delta = target - current;
            while (delta > 180) delta -= 360;
            while (delta < -180) delta += 360;

            double result = current + delta * factor;
            if (result < 0) result += 360;
            if (result >= 360) result -= 360;
            return result;
        }

        private void RebuildUiPath(List<PathPoint> rawPoints)
        {
            UiPathSegments.Clear();
            if (rawPoints.Count == 0) return;

            var segment = new PointCollection();
            PathPoint? last = null;

            foreach (var pt in rawPoints)
            {
                // 三维断点检测：超过 50 就是传送，不连线
                bool jumped = last.HasValue &&
                    DistanceSquared(last.Value, pt) > TeleportDistance * TeleportDistance;

                // 坐标转换 (Y翻转)
                double ux = (pt.X - ViewportLeftX) * ScaleX;
                double uy = CanvasHeight - (pt.Y - ViewportTopY) * ScaleY;
                bool inView = ux >= 0 && ux <= CanvasWidth && uy >= 0 && uy <= CanvasHeight;

                if (jumped || !inView)
                {
                    if (segment.Count > 1) UiPathSegments.Add(segment);
                    segment = new PointCollection();
                }

                if (inView) segment.Add(new Point(ux, uy));
                last = pt;
            }

            if (segment.Count > 1) UiPathSegments.Add(segment);
        }

        private static double DistanceSquared(PathPoint a, PathPoint b)
        {
            double dx = (double)a.X - b.X;
            double dy = (double)a.Y - b.Y;
            double dz = (double)a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz;
        }

        private readonly struct PathPoint
        {
            public readonly int X;
            public readonly int Y;
            public readonly int Z;

            public PathPoint(int x, int y, int z)
            {
                X = x;
                Y = y;
                Z = z;
            }
        }
    }
}
