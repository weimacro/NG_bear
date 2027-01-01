using NG_bear.core.Hud;
using NG_bear.core.Logging;
using NG_bear.core.Map;
using NG_bear.core.Platform;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NG_bear.core.Inventory
{
    /// <summary>
    /// 物品识别服务：
    ///   · 实时触发运行期间，检测循环按「识别速度」（默认 20ms）持续捕获画面，检测背包 / 储物箱界面并通知 UI 弹出「识别」按钮；
    ///   · 手动点击按钮 → 立即在后台线程识别一次；
    ///   · 开启自动识别 → 每次捕获都比对面板内容签名，界面内容出现 / 变化（如箱子滚动、换箱）立即在后台识别；
    ///     扫描本身约 1 秒一屏，由后台单线程串行处理最新画面，处理期间的新捕获不会排队积压；
    ///   · 储物箱按「打开会话」分配箱号：一次打开期间滚动多次识别都写入同一箱号（账本按行对齐合并去重），
    ///     关闭后再打开（哪怕是内容完全相同的箱子）也会分配新箱号、分别计数。
    ///
    /// 线程模型：检测循环与扫描都在后台线程；所有状态变化只通过 <see cref="StateChanged"/> 通知，
    /// 由界面层自行切回 UI 线程读取属性。
    /// </summary>
    public sealed class InventoryRecognitionService : IDisposable
    {
        /// <summary>空余时长（毫秒）：面板打开 / 画面内容变化后需停稳这么久才自动识别，避免滚动或动画中截到半成品。</summary>
        private const int AutoScanSettleMs = 450;
        /// <summary>未退出箱子的宽限（毫秒）：滚动 / 帧抖动导致面板瞬时识别失败时仍视为同一箱、同一会话。</summary>
        private const int ChestSessionGraceMs = 1000;
        /// <summary>长线扫描：箱子保持打开、画面停稳满该时长后默认扫描完成（提交已累计的行）。</summary>
        private const int ChestIdleCompleteMs = 800;
        /// <summary>面板签名变化占比达到该值视为内容变化（滚动 / 物品变动），触发自动重新识别。</summary>
        private const double AutoChangeRatio = 0.05;
        private const int DetectFrameMaxAgeMs = 400;
        private const int ScanFrameMaxAgeMs = 1000;
        private const int CoordinateFreshMs = 3000;
        private const long ErrorLogIntervalMs = 10000;

        private readonly IFrameProvider _frames;
        private readonly InventoryScanner _scanner;
        private readonly InventoryAtlas _atlas;
        private readonly InventoryOptionsStore _options;
        private readonly InventoryLedger _ledger;
        private readonly NotificationService _notifications;
        private readonly ILogService _log;
        private readonly PlayerCoordinateCache? _coordinates;
        private readonly FrameHistoryBuffer _observationBuffer = new();

        private readonly object _sync = new();
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private Task? _scanTask;
        private int _panel = (int)InventoryPanelKind.None;
        private int _anchorRight;
        private int _anchorTop;
        private int _frameWidth;
        private int _frameHeight;
        private long _panelOpenedTick;
        private int _sessionId;                 // 当前储物箱打开会话（0 = 未处于储物箱会话）
        private int _chestId;                   // 会话匹配到的箱子编号（0 = 身份待确认 / 无会话）
        private ChestMatchResult? _sessionMatch;
        private long _chestMissingSince;        // 面板离开储物箱后的宽限计时起点
        private byte[]? _lastScannedSignature;  // 最近一次识别所用画面的面板签名
        private byte[]? _currentSignature;      // 画面停稳跟踪：最近一次内容签名
        private long _signatureSameSince;       // 画面内容（面板签名）保持不变的起点
        private long _lastChestScanTick;        // 当前储物箱会话最近一次扫描完成时刻
        private bool _sessionSettledChecked;    // 本轮扫描后是否已做过「停稳默认完成」提交
        private bool _unloadWhenIdle;
        private volatile bool _scanning;
        private volatile string _message = "";
        private long _lastErrorLogTick;
        private bool _disposed;

        public InventoryRecognitionService(
            IFrameProvider frames,
            InventoryScanner scanner,
            InventoryAtlas atlas,
            InventoryOptionsStore options,
            InventoryLedger ledger,
            NotificationService notifications,
            ILogService log,
            PlayerCoordinateCache? coordinates = null)
        {
            _frames = frames;
            _scanner = scanner;
            _atlas = atlas;
            _options = options;
            _ledger = ledger;
            _notifications = notifications;
            _log = log;
            _coordinates = coordinates;
        }

        /// <summary>任意状态变化（界面出现 / 消失、开始 / 完成识别、参数修改、图集加载状态）。可能来自后台线程。</summary>
        public event Action? StateChanged;

        public InventoryOptions Options => _options.Current;

        public InventoryAtlas Atlas => _atlas;

        public InventoryLedger Ledger => _ledger;

        public bool IsScanning => _scanning;

        public InventoryPanelKind CurrentPanel => (InventoryPanelKind)Volatile.Read(ref _panel);

        /// <summary>当前打开的储物箱编号（0 表示当前没有处于储物箱会话）。</summary>
        public int CurrentChestId
        {
            get { lock (_sync) return _chestId; }
        }

        public bool IsRunning
        {
            get { lock (_sync) return _cts != null; }
        }

        /// <summary>界面上「物品识别」那一行状态说明。</summary>
        public string StatusText
        {
            get
            {
                if (!IsRunning) return "未启用（启动实时触发后生效）";

                string message;
                InventoryPanelKind panel;
                int chestId;
                bool scanning;
                lock (_sync)
                {
                    message = _message;
                    panel = (InventoryPanelKind)_panel;
                    chestId = _chestId;
                    scanning = _scanning;
                }

                if (_atlas.LoadError.Length > 0 && !_atlas.IsLoaded)
                    return "物品图集加载失败：" + _atlas.LoadError;

                if (scanning)
                    return panel == InventoryPanelKind.Chest && chestId > 0 ? $"正在识别储物箱 #{chestId}…" : "正在识别…";
                if (!_atlas.IsLoaded) return "物品图集加载中…";

                bool auto = _options.Current.AutoRecognize;
                if (panel != InventoryPanelKind.None)
                {
                    string target = PanelLabel(panel, chestId);
                    if (!auto) return $"已检测到{target}，点击「识别」按钮";
                    return string.IsNullOrEmpty(message)
                        ? $"已检测到{target}，自动识别中…"
                        : message + "（内容变化后自动更新）";
                }

                return string.IsNullOrEmpty(message) ? "监听中（等待打开背包 / 储物箱）…" : message;
            }
        }

        private static string PanelLabel(InventoryPanelKind panel, int chestId)
        {
            if (panel == InventoryPanelKind.Bag) return "我的背包";
            if (panel == InventoryPanelKind.Chest) return chestId > 0 ? $"储物箱 #{chestId}" : "储物箱（身份待确认）";
            return "";
        }

        /// <summary>按钮浮窗所需的锚点（当前检测帧的客户区像素坐标）。返回 false 表示当前没有可显示的界面。</summary>
        public bool TryGetAnchor(out int right, out int top, out int frameWidth, out int frameHeight)
        {
            lock (_sync)
            {
                right = _anchorRight;
                top = _anchorTop;
                frameWidth = _frameWidth;
                frameHeight = _frameHeight;
                return (InventoryPanelKind)_panel != InventoryPanelKind.None;
            }
        }

        /// <summary>实时触发开始后调用：启动检测循环，并后台预加载物品图集。</summary>
        public void Start()
        {
            lock (_sync)
            {
                if (_disposed || _cts != null) return;
                _cts = new CancellationTokenSource();
                _message = "";
                _chestId = 0;
                _sessionId = 0;
                _sessionMatch = null;
                _chestMissingSince = 0;
                _lastScannedSignature = null;
                _currentSignature = null;
                _signatureSameSince = 0;
                _lastChestScanTick = 0;
                _sessionSettledChecked = false;
                _observationBuffer.Clear();
                CancellationToken token = _cts.Token;
                _loopTask = Task.Run(() => LoopAsync(token));
            }

            // 后台预加载图集（失败由状态文本与日志提示）
            _ = PreloadAtlasAsync();

            RaiseStateChanged();
        }

        /// <summary>实时触发停止 / 功能关闭时调用：停止检测循环（扫描任务自行结束）。</summary>
        public void Stop()
        {
            CancellationTokenSource? cts;
            int activeSession;
            lock (_sync)
            {
                cts = _cts;
                _cts = null;
                activeSession = _sessionId;
                _sessionId = 0;
                _chestId = 0;
                _sessionMatch = null;
                _chestMissingSince = 0;
                _lastScannedSignature = null;
                _currentSignature = null;
                _signatureSameSince = 0;
                _lastChestScanTick = 0;
                _sessionSettledChecked = false;
                _observationBuffer.Clear();
                if ((InventoryPanelKind)_panel != InventoryPanelKind.None)
                {
                    _panel = (int)InventoryPanelKind.None;
                    _anchorRight = 0;
                    _anchorTop = 0;
                }
            }

            if (cts != null)
            {
                try { cts.Cancel(); } catch { /* 忽略 */ }
                cts.Dispose();
            }

            // 停止时结束未完成的储物箱会话：未确认的观察保存为待确认记录
            if (activeSession > 0) _ledger.EndChestSession(activeSession);

            RaiseStateChanged();
        }

        /// <summary>写回识别参数（识别速度 / 自动识别）。</summary>
        public bool TrySaveOptions(InventoryOptions options)
        {
            bool ok = _options.TrySave(options);
            if (ok) RaiseStateChanged();
            return ok;
        }

        /// <summary>请求手动识别（点击「识别」按钮）。返回 false 表示当前无法开始（未运行 / 无界面 / 正在识别）。</summary>
        public bool RequestScan()
        {
            if (!IsRunning) return false;
            if (CurrentPanel == InventoryPanelKind.None) return false;
            return TryStartScan("手动识别", notify: true);
        }

        /// <summary>关闭功能后释放图集内存；若正在识别则等识别结束后自动释放。</summary>
        public void ReleaseAtlas()
        {
            lock (_sync)
            {
                if (_scanning)
                {
                    _unloadWhenIdle = true;
                    return;
                }
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    // 若图集正在后台加载，先等它结束再释放，避免加载线程把内存又占回来
                    await _atlas.EnsureLoadedAsync().ConfigureAwait(false);
                }
                catch
                {
                    // 加载失败无需处理
                }
                _atlas.Unload();
                RaiseStateChanged();
            });
        }

        private async Task PreloadAtlasAsync()
        {
            try
            {
                await _atlas.EnsureLoadedAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Error("物品识别", $"物品图集加载失败：{ex.Message}");
            }

            RaiseStateChanged();
        }

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                int interval = _options.Current.ScanIntervalMs;
                try
                {
                    Tick();
                }
                catch (Exception ex)
                {
                    LogThrottled("界面检测异常", ex);
                }

                try
                {
                    await Task.Delay(interval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        /// <summary>按「识别速度」执行一次捕获：检测界面、维护箱号会话、自动识别（内容变化即触发后台扫描）。</summary>
        private void Tick()
        {
            using FrameLease lease = _frames.Acquire(DetectFrameMaxAgeMs);
            if (!lease.IsValid)
            {
                UpdatePanel(InventoryPanelKind.None, 0, 0, 0, 0);
                UpdateChestSession(InventoryPanelKind.None);
                return;
            }

            Mat frame = lease.Image;
            InventoryPanelKind panel = _scanner.DetectPanel(frame);
            if (panel == InventoryPanelKind.None)
            {
                // 纯场景帧：压入短时历史缓存，供下一次打开储物箱时构建准星目标观察（不新建截图线程）
                _observationBuffer.Push(frame, lease.Sequence, lease.TimestampMs);
                UpdatePanel(InventoryPanelKind.None, 0, 0, frame.Width, frame.Height);
                UpdateChestSession(InventoryPanelKind.None);
                return;
            }

            (int right, int top) = InventoryScanner.GetPanelAnchor(panel, frame);
            UpdatePanel(panel, right, top, frame.Width, frame.Height);
            UpdateChestSession(panel);

            long now = Environment.TickCount64;
            bool auto = _options.Current.AutoRecognize;

            // 持续跟踪画面签名：内容在变化（滚动 / 拿放材料）时把「稳定起点」不断顺延，
            // 停稳「空余时长」之后才自动识别，避免滚动过程中截到半成品画面
            byte[]? signature = null;
            if (auto || panel == InventoryPanelKind.Chest)
            {
                signature = _scanner.ComputeSignature(frame, panel);
                lock (_sync)
                {
                    if (_currentSignature == null || InventoryScanner.SignatureChangeRatio(_currentSignature, signature) >= AutoChangeRatio)
                    {
                        _currentSignature = signature;
                        _signatureSameSince = now;
                    }
                }
            }

            // 长线扫描：箱子未关闭且画面在最新位置停稳满「空余时长」→ 默认扫描完成，提交会话累计的行序列
            if (panel == InventoryPanelKind.Chest)
            {
                int commitSession = 0;
                lock (_sync)
                {
                    if (_sessionId != 0 && _chestId > 0 && _lastChestScanTick > 0 && !_scanning && !_sessionSettledChecked)
                    {
                        long stableSince = Math.Max(_lastChestScanTick, _signatureSameSince);
                        if (now - stableSince >= ChestIdleCompleteMs)
                        {
                            _sessionSettledChecked = true;
                            commitSession = _sessionId;
                        }
                    }
                }
                if (commitSession > 0)
                    _ledger.TryCommitSessionProgress(commitSession, DateTime.Now, "ScanSettled");
            }

            if (!auto) return;
            if (_scanning) return;

            long openedTick;
            long sameSince;
            byte[]? lastSignature;
            lock (_sync)
            {
                openedTick = _panelOpenedTick;
                sameSince = _signatureSameSince;
                lastSignature = _lastScannedSignature;
            }

            // 空余时长：面板刚打开 / 内容刚变化时先不扫，停稳后再扫
            long settleStart = Math.Max(openedTick, sameSince);
            if (now - settleStart < AutoScanSettleMs) return;

            // 与最近一次识别所用画面比对：内容没变（仍停在原画面）就不重复扫
            if (signature == null) signature = _scanner.ComputeSignature(frame, panel);
            if (lastSignature != null && InventoryScanner.SignatureChangeRatio(lastSignature, signature) < AutoChangeRatio)
                return;

            TryStartScan("自动识别", notify: false);
        }

        /// <summary>
        /// 储物箱会话维护：
        ///   · 检测到储物箱且当前无会话 → 分配 SessionId，用打开前历史帧构建准星目标观察，视觉匹配身份后开始会话；
        ///   · 面板离开储物箱超过宽限时间才结束会话（结束后未确认的观察写入待确认记录；下次打开是新的 Session）。
        /// </summary>
        private void UpdateChestSession(InventoryPanelKind panel)
        {
            if (panel == InventoryPanelKind.Chest)
            {
                bool started = false;
                List<string>? logs = null;
                lock (_sync)
                {
                    _chestMissingSince = 0;
                    if (_sessionId == 0 && _cts != null && !_disposed)
                    {
                        logs = new List<string>();
                        StartChestSessionLocked(Environment.TickCount64, logs);
                        started = _sessionId != 0;
                    }
                }

                // 日志必须在锁外写：LogService 会同步切回 UI 线程，持锁写日志会与 UI 线程读取状态互相等待
                WriteLogs(logs);
                if (started) RaiseStateChanged();
                return;
            }

            int ended = 0;
            lock (_sync)
            {
                if (_sessionId != 0)
                {
                    long now = Environment.TickCount64;
                    if (_chestMissingSince == 0)
                    {
                        _chestMissingSince = now;
                    }
                    else if (now - _chestMissingSince >= ChestSessionGraceMs)
                    {
                        ended = _sessionId;
                        _sessionId = 0;
                        _chestId = 0;
                        _sessionMatch = null;
                        _chestMissingSince = 0;
                        _lastChestScanTick = 0;
                        _sessionSettledChecked = false;
                    }
                }
            }

            if (ended > 0)
            {
                _ledger.EndChestSession(ended);
                RaiseStateChanged();
            }
        }

        /// <summary>
        /// 开始一次储物箱打开会话（调用方已持有 _sync）：
        /// 分配 SessionId → 用打开前历史帧构建准星目标观察 → 视觉身份匹配 → 创建会话。
        /// 匹配结论只决定是否关联已有 ChestId；Uncertain 时 ChestId = 0（不合并、不进入已确认库存）。
        /// 注意：这里只把日志写入 logs 收集，由调用方在释放 _sync 后再真正输出（防止与 UI 线程死锁）。
        /// </summary>
        private void StartChestSessionLocked(long openTickMs, List<string> logs)
        {
            int sessionId = _ledger.AllocateSessionId();
            string observationId = $"Obs_{sessionId:0000}";
            PlayerCoordinateSnapshot? player = _coordinates?.GetFresh(CoordinateFreshMs);
            ChestTargetObservation observation = _observationBuffer.BuildObservation(observationId, DateTime.Now, openTickMs, player);

            ChestMatchResult match = _ledger.MatchChest(observation);
            int chestId = _ledger.BeginChestSession(sessionId, observation, match);

            _sessionId = sessionId;
            _chestId = chestId;
            _sessionMatch = match;
            _lastChestScanTick = 0;
            _sessionSettledChecked = false;

            logs.Add(FormatObservation(sessionId, observation));
            logs.Add(
                $"[ChestRecognition] Session=Session_{sessionId:000} Match={match.OutcomeText} " +
                $"ChestId={(chestId > 0 ? $"Chest_{chestId:000}" : "-")} Evidence={(match.Evidence.Length > 0 ? match.Evidence : "-")} " +
                $"Confidence={match.Confidence:0.00} Candidates={(match.Candidates.Count > 0 ? string.Join(",", match.Candidates.Select(c => $"Chest_{c:000}")) : "-")} " +
                $"InventoryUpdated=false Reason=SessionStarted MatchReason={(match.Reason.Length > 0 ? match.Reason : "-")}");
        }

        private static string FormatObservation(int sessionId, ChestTargetObservation observation)
        {
            string player = observation.HasPlayerPosition
                ? $"{observation.PlayerWorld}({observation.PlayerX},{observation.PlayerY},{observation.PlayerZ})"
                : "-";
            string region = observation.RegionWidth > 0
                ? $"{observation.RegionX},{observation.RegionY},{observation.RegionWidth},{observation.RegionHeight}"
                : "-";
            return
                $"[ChestObservation] Session=Session_{sessionId:000} Obs={observation.ObservationId} Frames={observation.SampleFrames} " +
                $"Confidence={observation.Confidence:0.00} TargetRegion={region} Player={player} " +
                $"CameraDirection={(observation.CameraDirection.Length > 0 ? observation.CameraDirection : "-")} " +
                $"Failure={(observation.FailureReason.Length > 0 ? observation.FailureReason : "-")}";
        }

        /// <summary>在锁外输出日志（LogService 可能同步切回 UI 线程）。</summary>
        private void WriteLogs(List<string>? logs)
        {
            if (logs == null) return;
            foreach (string line in logs) _log.Info("物品识别", line);
        }

        private void UpdatePanel(InventoryPanelKind panel, int right, int top, int frameWidth, int frameHeight)
        {
            bool changed = false;
            lock (_sync)
            {
                InventoryPanelKind old = (InventoryPanelKind)_panel;
                if (old != panel || right != _anchorRight || top != _anchorTop
                    || frameWidth != _frameWidth || frameHeight != _frameHeight)
                {
                    _panel = (int)panel;
                    _anchorRight = right;
                    _anchorTop = top;
                    _frameWidth = frameWidth;
                    _frameHeight = frameHeight;
                    if (old != panel)
                    {
                        changed = true;
                        _panelOpenedTick = Environment.TickCount64;
                        _lastScannedSignature = null;
                        _currentSignature = null;
                        _signatureSameSince = _panelOpenedTick;
                    }
                }
            }

            if (changed) RaiseStateChanged();
        }

        private bool TryStartScan(string trigger, bool notify)
        {
            InventoryPanelKind panel;
            lock (_sync)
            {
                if (_disposed || _scanning || _cts == null) return false;
                panel = (InventoryPanelKind)_panel;
                if (panel == InventoryPanelKind.None) return false;
                _scanning = true;
                _message = "正在识别…";
            }

            RaiseStateChanged();

            Task task = Task.Run(() => RunScanAsync(panel, trigger, notify));
            lock (_sync) _scanTask = task;
            return true;
        }

        private async Task RunScanAsync(InventoryPanelKind panel, string trigger, bool notify)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await _atlas.EnsureLoadedAsync().ConfigureAwait(false);

                using FrameLease lease = _frames.Acquire(ScanFrameMaxAgeMs);
                if (!lease.IsValid)
                {
                    SetMessage("未获取到游戏画面，识别已取消");
                    return;
                }

                InventoryPanelKind actual = _scanner.DetectPanel(lease.Image);
                if (actual == InventoryPanelKind.None)
                {
                    SetMessage("背包 / 储物箱界面已关闭，识别已取消");
                    return;
                }
                panel = actual;

                // 记录本帧签名 + 取当前会话（储物箱会话兜底：若 Tick 尚未建立则在此建立）
                byte[] signature = _scanner.ComputeSignature(lease.Image, panel);
                int sessionId;
                int chestId;
                var startLogs = new List<string>();
                lock (_sync)
                {
                    _lastScannedSignature = signature;
                    if (panel == InventoryPanelKind.Chest && _sessionId == 0 && _cts != null && !_disposed)
                        StartChestSessionLocked(Environment.TickCount64, startLogs);
                    sessionId = _sessionId;
                    chestId = _chestId;
                }
                WriteLogs(startLogs);

                InventoryScanResult result = _scanner.Scan(lease.Image, panel);
                _ledger.ApplySessionScan(sessionId, result);

                if (panel == InventoryPanelKind.Chest)
                {
                    lock (_sync)
                    {
                        _lastChestScanTick = Environment.TickCount64;
                        _sessionSettledChecked = false;
                    }
                }

                int kinds;
                int total;
                CountResult(result, out kinds, out total);

                string label = panel == InventoryPanelKind.Chest
                    ? (chestId > 0 ? $"储物箱 #{chestId}" : "储物箱（身份待确认）")
                    : "背包";
                string msg = $"{(notify ? "识别完成" : "自动识别")}（{label}）：{kinds} 种，共 {total} 件，耗时 {sw.ElapsedMilliseconds} ms";
                if (result.UnknownCells > 0) msg += $"，未识别 {result.UnknownCells} 格";
                if (result.CoveredCells > 0) msg += $"，遮挡跳过 {result.CoveredCells} 格";

                SetMessage(msg);
                _log.Info("物品识别", msg);
                // 自动识别可能因滚动连续触发多次，只写日志不弹提示，避免刷屏
                if (notify) _notifications.Show(msg);
            }
            catch (Exception ex)
            {
                SetMessage("识别失败：" + ex.Message);
                _log.Error("物品识别", $"{trigger}失败：{ex}");
            }
            finally
            {
                bool unload;
                lock (_sync)
                {
                    _scanning = false;
                    unload = _unloadWhenIdle;
                    _unloadWhenIdle = false;
                }

                if (unload) _atlas.Unload();
                RaiseStateChanged();
            }
        }

        private static void CountResult(InventoryScanResult result, out int kinds, out int total)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            total = 0;
            foreach (InventoryGridScan grid in result.Grids)
            {
                foreach (InventoryCellResult cell in grid.Cells)
                {
                    if (cell.Status is not (InventoryCellStatus.Ok or InventoryCellStatus.Alias)) continue;
                    if (!cell.Quantity.HasValue || string.IsNullOrEmpty(cell.CanonicalName)) continue;
                    seen.Add(cell.CanonicalName);
                    total += cell.Quantity.Value;
                }
            }
            kinds = seen.Count;
        }

        private void SetMessage(string message)
        {
            lock (_sync) _message = message;
            RaiseStateChanged();
        }

        private void LogThrottled(string title, Exception ex)
        {
            long now = Environment.TickCount64;
            if (now - _lastErrorLogTick < ErrorLogIntervalMs) return;
            _lastErrorLogTick = now;
            _log.Warning("物品识别", $"{title}：{ex.Message}");
        }

        private void RaiseStateChanged()
        {
            try
            {
                StateChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _log.Warning("物品识别", $"状态通知处理异常：{ex.Message}");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            try { _scanTask?.Wait(2000); } catch { /* 忽略 */ }
            _atlas.Dispose();
        }
    }
}
