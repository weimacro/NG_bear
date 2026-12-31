using NG_bear.core.Fishing;
using NG_bear.core.Inventory;
using NG_bear.core.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace NG_bear.core.Automation
{
    /// <summary>
    /// 实时功能协调器：把「用户启用配置」翻译成「辅助运行期间的实时任务」。
    ///
    /// 负责半自动钓鱼与物品识别服务的启停协调，不处理图像识别、截图、输入或 HUD；
    /// Enabled（用户配置）与 TaskRunning（任务运行）严格分离，任何任务结束都不会改写配置。
    /// </summary>
    public sealed class RealtimeTaskCoordinator : IDisposable
    {
        // 全自动任务结束后延迟一小段时间再恢复半自动：
        // FishingController.Stop 最多等待 800ms，必须等 Stop 完整返回后再 Start，
        // 否则新任务的运行标记会被 Stop 末尾的清理逻辑覆盖。
        private const int RecoveryDelayMs = 1000;

        private readonly FishingController _fishing;
        private readonly RealtimeTaskSettings _settings;
        private readonly RealtimeFishingOptions _fishingOptions;
        private readonly InventoryRecognitionService _inventory;
        private readonly ILogService _log;
        private readonly object _sync = new();

        private bool _helperRunning;

        // 协调器自己正在启动任务：屏蔽 Start 触发的 StatusChanged，避免递归启动
        private bool _starting;

        private CancellationTokenSource? _recoveryCts;

        private volatile bool _lastStartFailed;
        private bool _disposed;

        public RealtimeTaskCoordinator(
            FishingController fishing,
            RealtimeTaskSettings settings,
            RealtimeFishingOptions fishingOptions,
            InventoryRecognitionService inventory,
            ILogService log)
        {
            _fishing = fishing;
            _settings = settings;
            _fishingOptions = fishingOptions;
            _inventory = inventory;
            _log = log;
            _fishing.StatusChanged += OnFishingStatusChanged;
            _inventory.StateChanged += RaiseStateChanged;
        }

        /// <summary>启用配置或任务运行状态变化；可能来自后台线程（钓鱼 StatusChanged）。</summary>
        public event Action? StateChanged;

        /// <summary>辅助是否正在运行（由 MainWindow 的生命周期通知维护）。</summary>
        public bool IsHelperRunning
        {
            get { lock (_sync) return _helperRunning; }
        }

        public bool IsEnabled(string id) => _settings.IsEnabled(id);

        /// <summary>半自动任务是否正在运行（手动抛竿模式）。</summary>
        public bool IsSemiAutoRunning => _fishing.IsRunning && _fishing.IsManualMode;

        /// <summary>全自动任务是否正在运行。</summary>
        public bool IsFullAutoRunning => _fishing.IsRunning && !_fishing.IsManualMode;

        /// <summary>
        /// 修改启用配置并立即持久化，然后按辅助状态决定是否启停任务。
        /// 返回 false 表示配置没有保存成功（此时不会改变运行状态）。
        /// </summary>
        public bool SetEnabled(string id, bool enabled)
        {
            if (!_settings.TrySetEnabled(id, enabled))
                return false;

            if (string.Equals(id, RealtimeTaskSettings.SemiAutoFishing, StringComparison.OrdinalIgnoreCase))
            {
                if (enabled)
                {
                    TryStartSemiAuto();
                }
                else
                {
                    _lastStartFailed = false;
                    lock (_sync)
                        CancelRecoveryLocked();
                    StopSemiAutoIfRunning();
                }
            }
            else if (string.Equals(id, RealtimeTaskSettings.ItemRecognition, StringComparison.OrdinalIgnoreCase))
            {
                if (enabled)
                {
                    StartInventoryIfEnabled();
                }
                else
                {
                    _inventory.Stop();
                    _inventory.ReleaseAtlas();
                }
            }

            _log.Info("实时任务", $"{(enabled ? "启用" : "关闭")}实时功能：{id}");
            RaiseStateChanged();
            return true;
        }

        /// <summary>辅助基础能力（截图 / 输入）已就绪：恢复所有已启用的实时任务。</summary>
        public void OnHelperStarted()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _helperRunning = true;
            }

            _log.Info("实时任务", "辅助已启动，检查已启用的实时功能");
            TryStartSemiAuto();
            StartInventoryIfEnabled();
            RaiseStateChanged();
        }

        /// <summary>辅助停止：停止依赖画面的钓鱼任务，但保留用户的启用配置。</summary>
        public void OnHelperStopped()
        {
            lock (_sync)
            {
                _helperRunning = false;
                CancelRecoveryLocked();
            }

            _log.Info("实时任务", "辅助已停止，停止实时任务（保留启用配置）");

            // 半自动、全自动都停止；不修改 Enabled
            if (_fishing.IsRunning)
                _fishing.Stop();

            // 物品识别依赖实时画面：停止检测并释放图集内存（启用配置保留，辅助再次启动时自动恢复）
            _inventory.Stop();
            _inventory.ReleaseAtlas();

            _lastStartFailed = false;
            RaiseStateChanged();
        }

        /// <summary>物品识别服务（实时触发页 / 物品清单窗使用）。</summary>
        public InventoryRecognitionService Inventory => _inventory;

        /// <summary>实时触发页「物品识别」状态文本。</summary>
        public string GetInventoryStatusText()
        {
            if (!_settings.IsEnabled(RealtimeTaskSettings.ItemRecognition))
                return "功能已关闭。开启后辅助启动时检测背包 / 储物箱界面；辅助未启动也可以提前开启。";

            if (!IsHelperRunning)
                return "已启用，等待辅助启动。";

            return "已启用，" + _inventory.StatusText;
        }

        private void StartInventoryIfEnabled()
        {
            if (_disposed) return;
            if (!_settings.IsEnabled(RealtimeTaskSettings.ItemRecognition)) return;
            if (!IsHelperRunning) return;
            _inventory.Start();
        }

        /// <summary>半自动钓鱼当前的时序参数（已夹取到允许范围）。</summary>
        public FishingOptions GetSemiAutoOptions() => _fishingOptions.Current;

        /// <summary>
        /// 保存半自动钓鱼的时序参数并立即持久化，然后按运行状态决定是否即时生效：
        ///   - 正在监测：直接更新控制器参数，不打断当前一轮；
        ///   - 未运行：只保存，下次启动监测时带上。
        /// 返回 false 表示保存失败（旧参数继续生效）。
        /// </summary>
        public bool TrySaveSemiAutoOptions(FishingOptions options)
        {
            FishingOptions normalized = options.Normalized();

            if (!_fishingOptions.TrySave(normalized))
                return false;

            _log.Info("实时任务",
                $"半自动钓鱼参数已更新：上钩超时 {normalized.BiteTimeoutMs / 1000} 秒 / 收杆超时 {normalized.ReelTimeoutMs / 1000} 秒");

            if (IsSemiAutoRunning)
                _fishing.ApplyOptions(normalized);

            RaiseStateChanged();
            return true;
        }

        /// <summary>给实时触发页显示的半自动状态：配置状态与运行状态分开表达。</summary>
        public string GetSemiAutoStatusText()
        {
            if (!_settings.IsEnabled(RealtimeTaskSettings.SemiAutoFishing))
                return "功能已关闭。开启后辅助启动时自动监测；辅助未启动也可以提前开启。";

            if (!IsHelperRunning)
                return "已启用，等待辅助启动。";

            if (IsFullAutoRunning)
                return "已启用，全自动任务运行中；结束后自动恢复半自动监测。";

            if (IsSemiAutoRunning)
                return $"已启用，正在监测。（{_fishing.StatusText}）";

            if (_lastStartFailed)
                return "已启用，启动失败，请查看日志。";

            return "已启用，等待运行条件。";
        }

        private void TryStartSemiAuto()
        {
            if (!_settings.IsEnabled(RealtimeTaskSettings.SemiAutoFishing)) return;

            lock (_sync)
            {
                if (_disposed || !_helperRunning || _starting) return;
                _starting = true;
            }

            try
            {
                // 全自动任务运行中：半自动保持等待，绝不抢占控制器
                if (_fishing.IsRunning) return;

                _fishing.Start(autoCast: false, options: _fishingOptions.Current);

                if (_fishing.IsRunning)
                {
                    _lastStartFailed = false;
                    _log.Info("实时任务", "半自动钓鱼监测已启动");
                }
                else
                {
                    _lastStartFailed = true;
                    _log.Warning("实时任务", $"半自动钓鱼监测启动失败：{_fishing.StatusText}");
                }

                // 启动与「关闭开关 / 停止辅助」并发时，以最新配置为准立即回滚
                if (_fishing.IsRunning
                    && (!_settings.IsEnabled(RealtimeTaskSettings.SemiAutoFishing) || !IsHelperRunning))
                {
                    if (_fishing.IsManualMode)
                        _fishing.Stop();
                }
            }
            finally
            {
                lock (_sync)
                    _starting = false;
            }

            RaiseStateChanged();
        }

        /// <summary>只停止半自动任务；全自动任务不归实时开关管，不能误停。</summary>
        private void StopSemiAutoIfRunning()
        {
            if (!_fishing.IsRunning || !_fishing.IsManualMode) return;

            _fishing.Stop();
        }

        private void OnFishingStatusChanged()
        {
            bool recover;
            lock (_sync)
            {
                if (_disposed) return;

                // 只恢复「全自动任务结束后」的半自动：手动模式被用户 / 干扰停止时不自动拉起
                recover = !_starting
                    && _helperRunning
                    && !_fishing.IsRunning
                    && !_fishing.IsManualMode
                    && _settings.IsEnabled(RealtimeTaskSettings.SemiAutoFishing);
            }

            if (recover)
            {
                // 不能在这个回调里同步 Start：该回调可能来自 FishingController.Stop 的等待过程，
                // 同步启动会被 Stop 末尾的清理覆盖。延迟到 Stop 完整返回后再启动。
                ScheduleRecovery();
                RaiseStateChanged();
            }
            else
            {
                RaiseStateChanged();
            }
        }

        /// <summary>延迟恢复半自动任务；重复的任务结束回调只会安排一次。</summary>
        private void ScheduleRecovery()
        {
            CancellationTokenSource cts;
            lock (_sync)
            {
                if (_disposed || _recoveryCts != null) return;

                cts = new CancellationTokenSource();
                _recoveryCts = cts;
            }

            CancellationToken token = cts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(RecoveryDelayMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                lock (_sync)
                {
                    // 已被新的恢复计划取代 / 已取消：这次不再执行
                    if (!ReferenceEquals(_recoveryCts, cts)) return;

                    _recoveryCts = null;
                    cts.Dispose();

                    if (_disposed) return;
                    if (!_helperRunning) return;
                    if (_fishing.IsRunning) return;
                    if (!_settings.IsEnabled(RealtimeTaskSettings.SemiAutoFishing)) return;
                }

                _log.Info("实时任务", "全自动任务已结束，恢复半自动监测");
                TryStartSemiAuto();
            });
        }

        private void CancelRecoveryLocked()
        {
            if (_recoveryCts == null) return;

            try { _recoveryCts.Cancel(); } catch { /* 已释放 / 已取消 */ }
            _recoveryCts.Dispose();
            _recoveryCts = null;
        }

        private void RaiseStateChanged()
        {
            try
            {
                StateChanged?.Invoke();
            }
            catch (Exception ex)
            {
                // 状态订阅者（UI）异常不能影响任务协调
                _log.Warning("实时任务", $"状态通知处理失败：{ex.Message}");
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                CancelRecoveryLocked();
            }

            _fishing.StatusChanged -= OnFishingStatusChanged;
            _inventory.StateChanged -= RaiseStateChanged;
        }
    }
}
