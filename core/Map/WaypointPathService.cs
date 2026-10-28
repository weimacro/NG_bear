using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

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
    /// </summary>
    public class WaypointPathService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly string _filePath;
        private Dictionary<Guid, List<WaypointPathPoint>> _paths = new();

        public WaypointPathService(string filePath)
        {
            _filePath = filePath;
            Load();
        }

        public IReadOnlyList<WaypointPathPoint> GetPath(Guid waypointId)
        {
            return _paths.TryGetValue(waypointId, out var path)
                ? path
                : Array.Empty<WaypointPathPoint>();
        }

        public bool HasPath(Guid waypointId)
        {
            return _paths.TryGetValue(waypointId, out var path) && path.Count > 0;
        }

        /// <summary>保存一条路径；点太少（或没有点）时视为清除</summary>
        public void SavePath(Guid waypointId, IEnumerable<WaypointPathPoint> points)
        {
            var list = points.ToList();
            if (list.Count < 2)
            {
                _paths.Remove(waypointId);
            }
            else
            {
                _paths[waypointId] = list;
            }

            Save();
        }

        private void Load()
        {
            if (!File.Exists(_filePath)) return;

            try
            {
                string json = File.ReadAllText(_filePath);
                _paths = JsonSerializer.Deserialize<Dictionary<Guid, List<WaypointPathPoint>>>(json)
                         ?? new Dictionary<Guid, List<WaypointPathPoint>>();
            }
            catch
            {
                _paths = new Dictionary<Guid, List<WaypointPathPoint>>();
            }
        }

        private void Save()
        {
            try
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                File.WriteAllText(_filePath, JsonSerializer.Serialize(_paths, JsonOptions));
            }
            catch { }
        }
    }
}
