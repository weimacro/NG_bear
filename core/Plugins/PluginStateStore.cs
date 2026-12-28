using NG_bear.core.Logging;
using NG_bear.core.Platform;
using System;
using System.Collections.Generic;

namespace NG_bear.core.Plugins
{
    /// <summary>
    /// 每个插件自己的启用开关：按插件 DLL 文件名持久化到 config\plugin_states.json。
    /// 没有记录的插件使用构造时传入的默认值（兼容旧版总开关；旧版没有配置时默认启用）。
    /// </summary>
    public sealed class PluginStateStore
    {
        private readonly string _path;
        private readonly ILogService _log;
        private readonly bool _defaultEnabled;
        private readonly object _sync = new();
        private readonly Dictionary<string, bool> _states = new(StringComparer.OrdinalIgnoreCase);

        public PluginStateStore(string path, ILogService log, bool defaultEnabled = true)
        {
            _path = path;
            _log = log;
            _defaultEnabled = defaultEnabled;
            Load();
        }

        /// <summary>读取某个插件的开关；没有记录时返回默认值。</summary>
        public bool IsEnabled(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            lock (_sync)
                return _states.TryGetValue(fileName, out bool enabled) ? enabled : _defaultEnabled;
        }

        /// <summary>
        /// 保存某个插件的开关并立即写盘。
        /// 写盘失败时回滚内存值并返回 false，避免界面显示成功、重启后丢失。
        /// </summary>
        public bool TrySetEnabled(string fileName, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            lock (_sync)
            {
                bool existed = _states.TryGetValue(fileName, out bool previous);
                if (existed && previous == enabled) return true;
                if (!existed && enabled == _defaultEnabled) return true;

                _states[fileName] = enabled;

                if (JsonFile.Save(_path, _states, out _, out string? error))
                    return true;

                if (existed) _states[fileName] = previous;
                else _states.Remove(fileName);

                _log.Error("插件", $"保存插件开关失败（{_path}）：{error}");
                return false;
            }
        }

        private void Load()
        {
            Dictionary<string, bool>? data = JsonFile.Load<Dictionary<string, bool>>(
                _path, out _, out string? error);

            if (error != null)
            {
                // 损坏文件先隔离备份，再以默认值继续运行，避免下次保存把它直接覆盖掉
                string? backup = JsonFile.Quarantine(_path);
                _log.Warning("插件",
                    backup == null
                        ? $"读取插件开关失败，已使用默认值：{error}"
                        : $"读取插件开关失败，已使用默认值（损坏文件备份为 {backup}）：{error}");
                return;
            }

            if (data == null) return;

            foreach (KeyValuePair<string, bool> pair in data)
                _states[pair.Key] = pair.Value;
        }
    }
}
