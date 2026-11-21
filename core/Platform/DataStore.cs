using System;
using System.IO;
using System.Threading;

namespace NG_bear.core.Platform
{
    /// <summary>
    /// 单个 JSON 文件的仓储：内存值 + 原子保存 + 外部修改热重载。
    ///
    /// 职责边界：只管「一个文件 ↔ 一个对象」的读写与变更通知；
    /// 业务校验、事件语义仍留在各自的业务类里（WaypointService / OverlayLayoutStore 等）。
    ///
    /// 数据安全约定：读取失败时 <see cref="LoadFailed"/> 为 true，磁盘文件被隔离成 .corrupt-*，
    /// 内存里保留上一次的好数据，避免「读到空 → 写回空」把用户数据清空。
    /// </summary>
    public sealed class DataStore<T> : IDisposable where T : class
    {
        private readonly string _path;
        private readonly object _lock = new();
        private readonly int _reloadDelayMs;

        private T? _value;
        private string? _raw;
        private bool _loadFailed;
        private bool _disposed;

        private FileSystemWatcher? _watcher;
        private Timer? _reloadTimer;

        public DataStore(string path, int reloadDelayMs = 300)
        {
            _path = path;
            _reloadDelayMs = reloadDelayMs;
            Load(quarantineOnError: true);
        }

        public string Path => _path;

        /// <summary>最近一次成功加载 / 保存的值；从未成功时为 null。</summary>
        public T? Value
        {
            get { lock (_lock) return _value; }
        }

        /// <summary>最近一次读取是否失败（失败时磁盘原文件已被隔离备份）。</summary>
        public bool LoadFailed
        {
            get { lock (_lock) return _loadFailed; }
        }

        /// <summary>外部修改并成功重载后触发，可能在后台线程。</summary>
        public event Action? Changed;

        /// <summary>从磁盘重新读取；返回「内容是否发生变化」。</summary>
        public bool Load(bool quarantineOnError = false)
        {
            T? value = JsonFile.Load<T>(_path, out string? raw, out string? error);

            if (error != null)
            {
                lock (_lock)
                {
                    _loadFailed = true;
                }

                if (quarantineOnError)
                {
                    string? backup = JsonFile.Quarantine(_path);
                    System.Diagnostics.Debug.WriteLine(
                        backup == null
                            ? $"[DataStore] 读取失败：{error}（隔离备份也失败）"
                            : $"[DataStore] 读取失败：{error}，已备份到 {backup}");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"[DataStore] 热重载失败，保留内存数据：{error}");
                }

                return false;
            }

            bool changed;
            lock (_lock)
            {
                changed = raw != _raw;
                _loadFailed = false;
                _value = value;
                _raw = raw;
            }

            return changed && value != null;
        }

        /// <summary>原子保存；成功后更新内存值。失败只记 Debug，不影响主流程。</summary>
        public bool Save(T value)
        {
            if (JsonFile.Save(_path, value, out string? raw, out string? error))
            {
                lock (_lock)
                {
                    _value = value;
                    _raw = raw;
                    _loadFailed = false;
                }

                return true;
            }

            System.Diagnostics.Debug.WriteLine($"[DataStore] 保存失败：{error}");
            return false;
        }

        /// <summary>开始监听文件的外部修改（编辑器保存 / 外部工具写盘）。</summary>
        public void StartWatching()
        {
            if (_disposed) return;

            lock (_lock)
            {
                if (_watcher != null) return;

                try
                {
                    string? directory = System.IO.Path.GetDirectoryName(_path);
                    if (string.IsNullOrEmpty(directory)) return;

                    Directory.CreateDirectory(directory);

                    _watcher = new FileSystemWatcher(directory, System.IO.Path.GetFileName(_path))
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        EnableRaisingEvents = true,
                    };
                    // 编辑器保存会连续触发多次事件，延迟合并后再读，避免读到写了一半的文件
                    _watcher.Changed += (_, _) => ScheduleReload();
                    _watcher.Created += (_, _) => ScheduleReload();
                    _watcher.Renamed += (_, _) => ScheduleReload();
                    _reloadTimer = new Timer(_ => ReloadFromDisk(), null, Timeout.Infinite, Timeout.Infinite);
                }
                catch
                {
                    // 监视失败不影响正常读写，只是没有实时刷新
                    _watcher?.Dispose();
                    _watcher = null;
                }
            }
        }

        private void ScheduleReload()
        {
            try
            {
                _reloadTimer?.Change(_reloadDelayMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                // 退出时监视器可能还有在途事件，忽略
            }
        }

        private void ReloadFromDisk()
        {
            if (Load()) Changed?.Invoke();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            lock (_lock)
            {
                _watcher?.Dispose();
                _watcher = null;
                _reloadTimer?.Dispose();
                _reloadTimer = null;
            }
        }
    }
}
