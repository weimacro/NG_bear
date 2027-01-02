using NG_bear.core.Logging;
using NG_bear.core.Platform;
using System;

namespace NG_bear.core.Inventory
{
    /// <summary>
    /// 物品识别的可调参数（实时触发页「物品识别」展开面板）：
    ///   · ScanIntervalMs：识别速度，自动检测背包 / 储物箱界面的轮询间隔（毫秒）；
    ///   · AutoRecognize：自动识别，检测到界面后直接执行识别，不再等点击「识别」按钮。
    /// </summary>
    public sealed class InventoryOptions
    {
        public const int DefaultIntervalMs = 20;
        public const int MinIntervalMs = 5;
        public const int MaxIntervalMs = 1000;

        public int ScanIntervalMs { get; set; } = DefaultIntervalMs;

        public bool AutoRecognize { get; set; }

        /// <summary>调试模式：开发测试用，开启后导出储物箱整箱拼接图 / 当前帧到 debug\chest_stitch。</summary>
        public bool DebugMode { get; set; }

        public InventoryOptions Normalized() => new()
        {
            ScanIntervalMs = Math.Clamp(ScanIntervalMs, MinIntervalMs, MaxIntervalMs),
            AutoRecognize = AutoRecognize,
            DebugMode = DebugMode,
        };
    }

    /// <summary>
    /// 物品识别参数的持久化：%AppData%\NG_bear\config\inventory_recognition.json。
    /// 写盘失败时回滚内存值并返回 false，避免「界面显示新值、重启后又变回旧值」。
    /// </summary>
    public sealed class InventoryOptionsStore
    {
        private readonly string _path;
        private readonly ILogService _log;
        private readonly object _sync = new();
        private InventoryOptions _options = new();

        public InventoryOptionsStore(string path, ILogService log)
        {
            _path = path;
            _log = log;
            Load();
        }

        public InventoryOptions Current
        {
            get { lock (_sync) return _options; }
        }

        public bool TrySave(InventoryOptions options)
        {
            InventoryOptions normalized = options.Normalized();

            lock (_sync)
            {
                InventoryOptions previous = _options;
                _options = normalized;

                if (JsonFile.Save(_path, normalized, out _, out string? error))
                    return true;

                _options = previous;
                _log.Error("物品识别", $"保存物品识别参数失败（{_path}）：{error}");
                return false;
            }
        }

        private void Load()
        {
            InventoryOptions? data = JsonFile.Load<InventoryOptions>(_path, out _, out string? error);

            if (error != null)
            {
                string? backup = JsonFile.Quarantine(_path);
                _log.Warning("物品识别",
                    backup == null
                        ? $"读取物品识别参数失败，已使用默认值：{error}"
                        : $"读取物品识别参数失败，已使用默认值（损坏文件备份为 {backup}）：{error}");
                return;
            }

            if (data == null) return;

            _options = data.Normalized();
        }
    }
}
