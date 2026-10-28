using CommunityToolkit.Mvvm.ComponentModel;
using NG_bear.core.Map;
using NG_bear.Views.Assets;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace NG_bear.ViewModels
{
    // 用于 UI 渲染的标点
    public partial class MapWaypointDisplay : ObservableObject
    {
        [ObservableProperty] private double uiX;
        [ObservableProperty] private double uiY;
        public string Name { get; set; } = "";
        public string IconText { get; set; } = "";
        public ImageSource? IconImage { get; set; }
        public bool HasIconImage => IconImage != null;
    }

    public partial class MapViewModel : ObservableObject
    {
        // 画布尺寸（固定 400x400，由 Viewbox 等比缩放）
        private const double CanvasWidth = 400;
        private const double CanvasHeight = 400;

        // 默认视口大小；地图比它小的世界（例如天空之城 1000）直接按地图大小铺满画布
        private const double DefaultViewSize = 2000;

        // 当前世界的可见范围与缩放，随世界切换重算（见 UpdateMapScale）
        private double _mapSize = 10000;
        private double _viewSize = DefaultViewSize;
        private double _scale = CanvasWidth / DefaultViewSize;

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

        /// <summary>当前世界的地图边长（背景图覆盖 0..MapSize 的整张地图）</summary>
        public double MapSize => _mapSize;

        /// <summary>当前视口覆盖的世界边长（背景图只显示这一块）</summary>
        public double ViewSize => _viewSize;

        // 按世界隔离的原始轨迹点（带 Z，用于判断三维传送）
        private readonly Dictionary<string, List<PathPoint>> _worldPaths = new();
        private string _currentWorldKey = "";

        // 朝向采样：时间窗口内的原始坐标
        private readonly List<(double X, double Y, long Time)> _directionSamples = new();

        // 标点数据：世界切换或主界面增删改时从 WaypointService 重新拉取
        private WaypointService? _waypointService;
        private readonly List<Waypoint> _worldWaypoints = new();
        private string _loadedWaypointsWorld = "";
        private int _loadedWaypointsNumber = int.MinValue;

        /// <summary>标点数据源（由 HudManager 注入；占位 ViewModel 也共用同一个服务）</summary>
        public WaypointService? WaypointSource
        {
            get => _waypointService;
            set
            {
                _waypointService = value;
                RefreshWaypoints();
            }
        }

        /// <summary>主界面增删改 / 外部改了 JSON 之后，重新拉当前世界的标点</summary>
        public void RefreshWaypoints()
        {
            LoadWaypoints(WorldName, WorldNumber);
        }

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

            // 不同世界地图大小不同（天空之城 1000、无界之地 2000…），换算比例跟着世界走
            UpdateMapScale(worldKey);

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
            double halfW = _viewSize / 2;
            double halfH = _viewSize / 2;
            double centerWorldX = Math.Clamp(x, halfW, _mapSize - halfW);
            double centerWorldY = Math.Clamp(y, halfH, _mapSize - halfH);

            ViewportLeftX = centerWorldX - halfW;
            ViewportTopY = centerWorldY - halfH;

            // 玩家在画布上的 UI 坐标 (Y 轴翻转：屏幕向下为正，游戏北向为正)
            PlayerUiX = (x - ViewportLeftX) * _scale;
            PlayerUiY = CanvasHeight - (y - ViewportTopY) * _scale;

            // ===== 5. 重建轨迹渲染段 =====
            RebuildUiPath(path);

            // ===== 6. 标点：换世界时重拉当前世界的标点，并在进入非主世界时提示最近的几个 =====
            UpdateWaypoints(worldKey, worldNum);
        }

        /// <summary>
        /// 按世界的地图大小重算可见范围与缩放：
        /// 地图小于默认视口时整张地图铺满画布，大地图仍保持 2000 的局部视口。
        /// </summary>
        private void UpdateMapScale(string worldName)
        {
            double size = MapWorlds.MapSize(worldName);
            if (size <= 0) size = 10000;

            _mapSize = size;
            _viewSize = Math.Min(DefaultViewSize, size);
            _scale = CanvasWidth / _viewSize;
        }

        /// <summary>标点刷新：世界 / 编号变化时重拉；否则只按新视口重算位置</summary>
        private void UpdateWaypoints(string worldName, int worldNumber)
        {
            // 世界名可能因为 OCR 抖动为空：沿用上次加载过的世界，避免标点闪没
            string targetWorld = string.IsNullOrEmpty(worldName) ? _loadedWaypointsWorld : worldName;

            if (targetWorld != _loadedWaypointsWorld || worldNumber != _loadedWaypointsNumber)
                LoadWaypoints(targetWorld, worldNumber);
            else
                RebuildWaypointsUi();
        }

        private void LoadWaypoints(string worldName, int worldNumber)
        {
            _loadedWaypointsWorld = worldName;
            _loadedWaypointsNumber = worldNumber;

            _worldWaypoints.Clear();
            if (_waypointService != null && !string.IsNullOrEmpty(worldName))
            {
                var matched = _waypointService.GetByWorld(worldName, worldNumber);

                // 地图标题 OCR 出的编号（实际频道）常和保存标点时的编号对不上，
                // 严格匹配为空时退化为「该世界全部标点」，避免整张地图一个标点都不画。
                // 主世界不退化：它的编号就是频道，混在一起反而看不清。
                if (matched.Count == 0 && worldName != MapWorlds.MainWorldName)
                {
                    matched = _waypointService.GetAll()
                        .Where(w => w.WorldName == worldName)
                        .OrderBy(w => w.Order)
                        .ToList();
                }

                _worldWaypoints.AddRange(matched);
            }

            RebuildWaypointsUi();
        }

        /// <summary>按当前视口把标点换算成画布坐标（离画布太远的不画）</summary>
        private void RebuildWaypointsUi()
        {
            WaypointsUi.Clear();
            if (_worldWaypoints.Count == 0) return;

            foreach (var waypoint in _worldWaypoints)
            {
                double uiX = (waypoint.X - ViewportLeftX) * _scale;
                double uiY = CanvasHeight - (waypoint.Y - ViewportTopY) * _scale;

                if (uiX < -20 || uiX > CanvasWidth + 20 || uiY < -20 || uiY > CanvasHeight + 20)
                    continue;

                bool isImage = WaypointIcons.IsImageIcon(waypoint.Icon);
                WaypointsUi.Add(new MapWaypointDisplay
                {
                    Name = waypoint.Name,
                    UiX = uiX,
                    UiY = uiY,
                    IconText = isImage ? "" : waypoint.Icon,
                    IconImage = isImage ? WaypointIcons.LoadImage(waypoint.Icon) : null
                });
            }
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
                double ux = (pt.X - ViewportLeftX) * _scale;
                double uy = CanvasHeight - (pt.Y - ViewportTopY) * _scale;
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
