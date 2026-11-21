using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace NG_bear.core.Map
{
    /// <summary>
    /// 标点 / 收纳文件夹的增删改查与本地持久化。
    /// 单例注册（见 App.xaml.cs），文件放在 %AppData%\NG_bear\：
    ///   waypoints.json          —— 标点列表
    ///   waypoint_folders.json   —— 收纳文件夹（单独一个文件，兼容旧版只有标点的数据）
    /// 文件被外部直接编辑时会自动重新加载，并触发 <see cref="Changed"/>。
    /// </summary>
    public class WaypointService : IDisposable
    {
        // 外部编辑器保存时会连续触发多次文件事件，统一延迟一下再读，避免读到写了一半的内容
        private const int ReloadDelayMs = 300;

        private readonly string _filePath;
        private readonly string _folderFilePath;
        private readonly object _gate = new();
        private readonly Timer _reloadTimer;
        private readonly FileSystemWatcher? _watcher;

        private List<Waypoint> _waypoints = new();
        private List<WaypointFolder> _folders = new();

        // 最近一次读到 / 写入的原始 JSON，用来区分「外部改动」和「自己刚保存」
        private string? _lastWaypointSnapshot;
        private string? _lastFolderSnapshot;

        /// <summary>磁盘文件被外部修改并成功重新加载后触发（可能在后台线程）</summary>
        public event EventHandler? Changed;

        public WaypointService(string filePath)
        {
            _filePath = filePath;
            _folderFilePath = Path.Combine(
                Path.GetDirectoryName(filePath) ?? string.Empty, "waypoint_folders.json");

            Load();

            _reloadTimer = new Timer(_ => ReloadFromDisk(), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = TryCreateWatcher();
        }

        public List<Waypoint> GetAll() => _waypoints;

        /// <summary>获取指定世界的标点，按分组内序号排序</summary>
        public List<Waypoint> GetByWorld(string worldName, int worldNumber)
        {
            return _waypoints
                .Where(w => WorldMatches(w.WorldName, w.WorldNumber, worldName, worldNumber))
                .OrderBy(w => w.Order)
                .ToList();
        }

        /// <summary>
        /// OCR 场景下取标点。地图标题读出的世界 / 编号经常和保存标点时选的不一致：
        /// 世界名为空时返回全部标点；主世界严格按编号匹配；
        /// 其他世界严格匹配为空时退化为该世界的全部标点，避免一个标点都不显示。
        /// </summary>
        public List<Waypoint> GetByOcrWorld(string worldName, int worldNumber)
        {
            if (string.IsNullOrEmpty(worldName))
            {
                return _waypoints
                    .OrderBy(w => w.WorldName)
                    .ThenBy(w => w.Order)
                    .ToList();
            }

            var matched = GetByWorld(worldName, worldNumber);
            if (matched.Count == 0 && worldName != MapWorlds.MainWorldName)
            {
                matched = _waypoints
                    .Where(w => w.WorldName == worldName)
                    .OrderBy(w => w.Order)
                    .ToList();
            }

            return matched;
        }

        /// <summary>获取指定世界的收纳文件夹</summary>
        public List<WaypointFolder> GetFoldersByWorld(string worldName, int worldNumber)
        {
            return _folders
                .Where(f => WorldMatches(f.WorldName, f.WorldNumber, worldName, worldNumber))
                .OrderBy(f => f.Order)
                .ToList();
        }

        /// <summary>
        /// 主世界严格按编号匹配；其他世界额外带上「不限制」(WorldNumber = 0) 的条目，
        /// 这类条目会出现在该世界的每个编号下。
        /// </summary>
        private static bool WorldMatches(string itemWorldName, int itemWorldNumber, string worldName, int worldNumber)
        {
            if (itemWorldName != worldName) return false;
            if (worldName == MapWorlds.MainWorldName) return itemWorldNumber == worldNumber;
            if (worldNumber <= MapWorlds.NoNumberLimit) return true;
            return itemWorldNumber == worldNumber || itemWorldNumber == MapWorlds.NoNumberLimit;
        }

        public WaypointFolder AddFolder(string name, string worldName, int worldNumber)
        {
            var folder = new WaypointFolder
            {
                Name = string.IsNullOrWhiteSpace(name) ? "新建文件夹" : name.Trim(),
                WorldName = worldName,
                WorldNumber = worldNumber,
                Order = _folders
                    .Where(f => f.WorldName == worldName && f.WorldNumber == worldNumber)
                    .Select(f => f.Order)
                    .DefaultIfEmpty(-1)
                    .Max() + 1
            };

            _folders.Add(folder);
            SaveFolders();
            return folder;
        }

        public void RenameFolder(Guid id, string name)
        {
            var folder = _folders.FirstOrDefault(f => f.Id == id);
            if (folder == null || string.IsNullOrWhiteSpace(name)) return;

            folder.Name = name.Trim();
            SaveFolders();
        }

        /// <summary>删除文件夹：里面的标点回到列表根部，不会被一起删掉</summary>
        public void DeleteFolder(Guid id)
        {
            if (_folders.RemoveAll(f => f.Id == id) == 0) return;

            foreach (var waypoint in _waypoints.Where(w => w.FolderId == id))
                waypoint.FolderId = null;

            SaveFolders();
            Save();
        }

        /// <summary>
        /// 拖动排序：把标点移动到 folderId 分组里、beforeWaypointId 之前。
        /// beforeWaypointId 为 null 表示放到该分组末尾。
        /// </summary>
        public void MoveWaypoint(Guid waypointId, Guid? folderId, Guid? beforeWaypointId)
        {
            var waypoint = _waypoints.FirstOrDefault(w => w.Id == waypointId);
            if (waypoint == null || waypointId == beforeWaypointId) return;

            var siblings = _waypoints
                .Where(w => w.Id != waypointId &&
                            w.FolderId == folderId &&
                            w.WorldName == waypoint.WorldName)
                .OrderBy(w => w.Order)
                .ToList();

            int index = beforeWaypointId == null
                ? siblings.Count
                : siblings.FindIndex(w => w.Id == beforeWaypointId);
            if (index < 0) index = siblings.Count;

            waypoint.FolderId = folderId;
            siblings.Insert(index, waypoint);

            for (int i = 0; i < siblings.Count; i++)
                siblings[i].Order = i;

            Save();
        }

        /// <summary>
        /// 批量修改：只动世界 / 编号 / 图标，坐标保持不变。
        /// 文件夹归属保持不动 —— 换世界后标点会临时显示在新世界的根部，切回原世界仍在原文件夹里。
        /// </summary>
        public void ApplyBatch(
            IReadOnlyCollection<Guid> ids,
            bool updateWorld,
            string worldName,
            int worldNumber,
            bool updateIcon,
            string icon)
        {
            var targets = ids.ToHashSet();

            foreach (var waypoint in _waypoints.Where(w => targets.Contains(w.Id)))
            {
                if (updateWorld)
                {
                    waypoint.WorldName = worldName;
                    waypoint.WorldNumber = worldNumber;
                }

                if (updateIcon && !string.IsNullOrWhiteSpace(icon))
                    waypoint.Icon = icon;
            }

            Save();
        }

        /// <summary>按 Id 判断是新增还是覆盖，写盘后再返回</summary>
        public void AddOrUpdate(Waypoint waypoint)
        {
            var existing = _waypoints.FirstOrDefault(w => w.Id == waypoint.Id);
            if (existing != null)
            {
                // 文件夹归属和排序由拖动维护，编辑弹窗不参与
                existing.Name = waypoint.Name;
                existing.WorldName = waypoint.WorldName;
                existing.WorldNumber = waypoint.WorldNumber;
                existing.X = waypoint.X;
                existing.Y = waypoint.Y;
                existing.Z = waypoint.Z;
                existing.Icon = waypoint.Icon;
            }
            else
            {
                waypoint.Order = NextOrder(waypoint);
                _waypoints.Add(waypoint);
            }
            Save();
        }

        public void Delete(Guid id)
        {
            _waypoints.RemoveAll(w => w.Id == id);
            Save();
        }

        /// <summary>新增标点追加到所在分组（根部或某个文件夹）的末尾</summary>
        private int NextOrder(Waypoint waypoint)
        {
            return _waypoints
                .Where(w => w.FolderId == waypoint.FolderId &&
                            w.WorldName == waypoint.WorldName)
                .Select(w => w.Order)
                .DefaultIfEmpty(-1)
                .Max() + 1;
        }

        private void Load()
        {
            // 启动时读取失败（文件损坏）：把原文件隔离成 .corrupt-*，避免下一次保存把用户数据覆盖掉，
            // 同时当作没有数据继续启动。热重载路径不隔离，防止误伤正被外部写入的正常文件。
            _waypoints = ReadJson<List<Waypoint>>(_filePath, out var waypointJson, quarantineOnError: true) ?? new();
            _lastWaypointSnapshot = waypointJson;

            _folders = ReadJson<List<WaypointFolder>>(_folderFilePath, out var folderJson, quarantineOnError: true) ?? new();
            _lastFolderSnapshot = folderJson;
        }

        private static T? ReadJson<T>(string path, out string? raw, bool quarantineOnError = false)
        {
            T? value = JsonFile.Load<T>(path, out raw, out string? error);
            if (error != null)
            {
                raw = null;
                if (quarantineOnError)
                {
                    string? backup = JsonFile.Quarantine(path);
                    System.Diagnostics.Debug.WriteLine(
                        $"[WaypointService] 读取 {path} 失败：{error}；备份：{backup ?? "失败"}");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"[WaypointService] 热重载 {path} 失败，保留内存数据：{error}");
                }
            }

            return value;
        }

        private FileSystemWatcher? TryCreateWatcher()
        {
            try
            {
                var directory = Path.GetDirectoryName(_filePath);
                if (string.IsNullOrEmpty(directory)) return null;

                // 第一次运行时目录可能还不存在，先建好才能监视
                Directory.CreateDirectory(directory);

                // 一个监视器同时盯 waypoints.json 和 waypoint_folders.json
                var watcher = new FileSystemWatcher(directory, "waypoint*.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    EnableRaisingEvents = true
                };

                // 编辑器保存方式不同（直接写 / 临时文件改名）触发的事件也不同，统一收下
                watcher.Changed += (_, _) => ScheduleReload();
                watcher.Created += (_, _) => ScheduleReload();
                watcher.Renamed += (_, _) => ScheduleReload();
                return watcher;
            }
            catch
            {
                // 监视失败不影响正常读写，只是没有实时刷新
                return null;
            }
        }

        private void ScheduleReload()
        {
            try
            {
                _reloadTimer.Change(ReloadDelayMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                // 程序退出时监视器可能还有在途事件，忽略即可
            }
        }

        private void ReloadFromDisk()
        {
            try
            {
                bool changed = false;

                var waypoints = ReadJson<List<Waypoint>>(_filePath, out var waypointJson);
                if (waypointJson != null && waypointJson != _lastWaypointSnapshot && waypoints != null)
                {
                    lock (_gate)
                    {
                        _waypoints = waypoints;
                        _lastWaypointSnapshot = waypointJson;
                    }
                    changed = true;
                }

                var folders = ReadJson<List<WaypointFolder>>(_folderFilePath, out var folderJson);
                if (folderJson != null && folderJson != _lastFolderSnapshot && folders != null)
                {
                    lock (_gate)
                    {
                        _folders = folders;
                        _lastFolderSnapshot = folderJson;
                    }
                    changed = true;
                }

                if (changed) Changed?.Invoke(this, EventArgs.Empty);
            }
            catch
            {
                // 文件被占用 / 权限不足等：忽略这次，等下一次文件事件
            }
        }

        private void Save()
        {
            if (!JsonFile.Save(_filePath, _waypoints, out string? json, out string? error))
            {
                System.Diagnostics.Debug.WriteLine($"[WaypointService] 保存标点失败：{error}");
                return;
            }

            lock (_gate)
            {
                _lastWaypointSnapshot = json;
            }

            // 主界面增删改 / 拖动后也通知一遍，地图 HUD 才能同步刷新
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void SaveFolders()
        {
            if (!JsonFile.Save(_folderFilePath, _folders, out string? json, out string? error))
            {
                System.Diagnostics.Debug.WriteLine($"[WaypointService] 保存文件夹失败：{error}");
                return;
            }

            lock (_gate)
            {
                _lastFolderSnapshot = json;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            _watcher?.Dispose();
            _reloadTimer.Dispose();
        }
    }
}
