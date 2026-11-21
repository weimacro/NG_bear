using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Map
{
    /// <summary>路径上的一个点（世界坐标）</summary>
    public class WaypointPathPoint
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Z { get; set; }
    }

    /// <summary>
    /// 标点路径存储：一个标点对应一条录制好的路径，写到 waypoint_paths.json。
    /// 路径跟标点走，删掉标点时路径文件里会留下一条孤儿记录（重新建同名标点用不上），
    /// 这里不做清理，避免误删。
    /// 读写走 DataStore：原子保存，损坏文件不会把已有路径写没。
    /// </summary>
    public class WaypointPathService
    {
        private readonly DataStore<Dictionary<Guid, List<WaypointPathPoint>>> _store;

        public WaypointPathService(string filePath)
        {
            _store = new DataStore<Dictionary<Guid, List<WaypointPathPoint>>>(filePath);
        }

        public IReadOnlyList<WaypointPathPoint> GetPath(Guid waypointId)
        {
            var paths = _store.Value;
            return paths != null && paths.TryGetValue(waypointId, out var path)
                ? path
                : Array.Empty<WaypointPathPoint>();
        }

        public bool HasPath(Guid waypointId)
        {
            var paths = _store.Value;
            return paths != null
                && paths.TryGetValue(waypointId, out var path)
                && path.Count > 0;
        }

        /// <summary>保存一条路径；点太少（或没有点）时视为清除</summary>
        public void SavePath(Guid waypointId, IEnumerable<WaypointPathPoint> points)
        {
            var paths = _store.Value ?? new Dictionary<Guid, List<WaypointPathPoint>>();

            var list = points.ToList();
            if (list.Count < 2)
                paths.Remove(waypointId);
            else
                paths[waypointId] = list;

            _store.Save(paths);
        }
    }
}
