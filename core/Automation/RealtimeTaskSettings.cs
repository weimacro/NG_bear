using NG_bear.core.Logging;
using NG_bear.core.Platform;
using System;
using System.Collections.Generic;

namespace NG_bear.core.Automation
{
    /// <summary>
    /// 实时功能启用配置：只保存「用户是否启用」，不保存任务是否正在运行。
    /// 持久化到 %AppData%\NG_bear\config\realtime_tasks.json，修改后立即写盘；
    /// 辅助停止不会修改这里的值。
    /// </summary>
    public sealed class RealtimeTaskSettings
    {
        /// <summary>半自动钓鱼（实时监测）。</summary>
        public const string SemiAutoFishing = "semi_auto_fishing";

        /// <summary>物品识别（检测背包 / 储物箱界面，弹出「识别」按钮或自动识别）。</summary>
        public const string ItemRecognition = "item_recognition";

        private readonly string _path;
        private readonly ILogService _log;
        private readonly object _sync = new();
        private readonly Dictionary<string, bool> _enabled = new(StringComparer.OrdinalIgnoreCase);

        public RealtimeTaskSettings(string path, ILogService log)
        {
            _path = path;
            _log = log;
            Load();
        }

        /// <summary>读取启用状态；没有配置或配置为 false 都返回 false。</summary>
        public bool IsEnabled(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            lock (_sync)
                return _enabled.TryGetValue(id, out bool enabled) && enabled;
        }

        /// <summary>
        /// 保存启用状态并立即持久化。
        /// 写盘失败时回滚内存值并返回 false，避免「界面显示已启用、重启后却丢失」。
        /// </summary>
        public bool TrySetEnabled(string id, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            lock (_sync)
            {
                bool existed = _enabled.TryGetValue(id, out bool previous);
                if (existed && previous == enabled) return true;

                _enabled[id] = enabled;

                if (JsonFile.Save(_path, _enabled, out _, out string? error))
                    return true;

                if (existed) _enabled[id] = previous;
                else _enabled.Remove(id);

                _log.Error("实时任务", $"保存实时功能配置失败（{_path}）：{error}");
                return false;
            }
        }

        private void Load()
        {
            Dictionary<string, bool>? data = JsonFile.Load<Dictionary<string, bool>>(
                _path, out _, out string? error);

            if (error != null)
            {
                // 损坏文件先隔离备份，再以默认配置继续运行，避免下次保存把它直接覆盖掉
                string? backup = JsonFile.Quarantine(_path);
                _log.Warning("实时任务",
                    backup == null
                        ? $"读取实时功能配置失败，已使用默认配置：{error}"
                        : $"读取实时功能配置失败，已使用默认配置（损坏文件备份为 {backup}）：{error}");
                return;
            }

            if (data == null) return;

            foreach (KeyValuePair<string, bool> pair in data)
                _enabled[pair.Key] = pair.Value;
        }
    }
}
