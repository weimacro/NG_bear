using NG_bear.core.Fishing;
using NG_bear.core.Logging;
using NG_bear.core.Platform;

namespace NG_bear.core.Automation
{
    /// <summary>
    /// 半自动钓鱼的时序参数（只服务实时触发页）：
    /// 持久化到 %AppData%\NG_bear\config\semi_auto_fishing.json。
    /// 独立任务页的卡片参数是另一份、不落盘，两者互不影响。
    /// </summary>
    public sealed class RealtimeFishingOptions
    {
        private readonly string _path;
        private readonly ILogService _log;
        private readonly object _sync = new();
        private FishingOptions _options = new();

        public RealtimeFishingOptions(string path, ILogService log)
        {
            _path = path;
            _log = log;
            Load();
        }

        /// <summary>当前生效参数（读取时已夹取到允许范围）。</summary>
        public FishingOptions Current
        {
            get { lock (_sync) return _options; }
        }

        /// <summary>
        /// 保存参数并立即写盘。
        /// 写盘失败时回滚内存值并返回 false，避免「界面显示新值、重启后却变回旧值」。
        /// </summary>
        public bool TrySave(FishingOptions options)
        {
            FishingOptions normalized = options.Normalized();

            lock (_sync)
            {
                FishingOptions previous = _options;
                _options = normalized;

                if (JsonFile.Save(_path, normalized, out _, out string? error))
                    return true;

                _options = previous;
                _log.Error("实时任务", $"保存半自动钓鱼参数失败（{_path}）：{error}");
                return false;
            }
        }

        private void Load()
        {
            FishingOptions? data = JsonFile.Load<FishingOptions>(_path, out _, out string? error);

            if (error != null)
            {
                // 损坏文件先隔离备份，再以默认参数继续运行，避免下次保存把它直接覆盖掉
                string? backup = JsonFile.Quarantine(_path);
                _log.Warning("实时任务",
                    backup == null
                        ? $"读取半自动钓鱼参数失败，已使用默认值：{error}"
                        : $"读取半自动钓鱼参数失败，已使用默认值（损坏文件备份为 {backup}）：{error}");
                return;
            }

            if (data == null) return;

            _options = data.Normalized();
        }
    }
}
