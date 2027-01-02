using NG_bear.core.Hud;
using NG_bear.core.Logging;
using NG_bear.core.Map;
using NG_bear.core.Platform;
using NG_bear.core.Plugins;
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
        private const double AutoChangeRatio = 0.01;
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
        private readonly NG_bear.core.Plugins.ChestPositionService? _chestPositions;
        private readonly ItemTrackingService? _tracking;
        private readonly InventoryCategoryService? _categories;
        private readonly ChestStitchDebugExporter? _debugExporter;
        private readonly FrameHistoryBuffer _observationBuffer = new();
        private readonly ChestGridStitcher _stitcher = new();
        private byte[]? _lastStitchSignature;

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
        // 当前会话严格绑定的箱子坐标（来自箱子位置插件）；坐标变化必须立即切会话，禁止跨箱子拼接/识别
        private bool _sessionHasChestPosition;
        private int _sessionChestX;
        private int _sessionChestY;
        private int _sessionChestZ;
        private int _sessionChestProcessId;
        private int _sessionGeneration;         // 会话代次：每次开始/结束会话自增，后台扫描结果据此丢弃过期结果
        private int _lastChestSamplePid;
        private volatile bool _itemInteractionActive; // 检测到数量输入弹窗/拿放中：暂停喂拼接与识别
        private int _interactionEpoch;          // 拿放状态切换代次：交互前开始的扫描结果一律丢弃
        private int _signatureVersion;          // 面板内容签名变化代次：扫描期间内容变化则丢弃过期结果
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
            PlayerCoordinateCache? coordinates = null,
            NG_bear.core.Plugins.ChestPositionService? chestPositions = null,
            ItemTrackingService? tracking = null,
            InventoryCategoryService? categories = null,
            ChestStitchDebugExporter? debugExporter = null)
        {
            _frames = frames;
            _scanner = scanner;
            _atlas = atlas;
            _options = options;
            _ledger = ledger;
            _notifications = notifications;
            _log = log;
            _coordinates = coordinates;
            _chestPositions = chestPositions;
            _tracking = tracking;
            _categories = categories;
            _debugExporter = debugExporter;
        }

        /// <summary>物品追踪服务（纯视觉模式需求材料高亮 / HUD 控制台追踪页）。</summary>
        public ItemTrackingService? Tracking => _tracking;

        /// <summary>物品清单分类服务（可扩展分类提供者）。</summary>
        public InventoryCategoryService? Categories => _categories;

        /// <summary>是否处于仓库模式：只有箱子位置插件已启用并注入成功时才写入仓库账本。</summary>
        public bool IsWarehouseMode => _chestPositions?.HasActiveSource == true;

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

                if (panel != InventoryPanelKind.None && !IsWarehouseMode)
                    return "纯视觉模式：物品追踪（未启用箱子位置插件，不写入仓库）";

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
                ClearSessionChestPositionLocked();
                _sessionGeneration++;
                _chestMissingSince = 0;
                _lastScannedSignature = null;
                _currentSignature = null;
                _signatureSameSince = 0;
                _lastChestScanTick = 0;
                _sessionSettledChecked = false;
                _itemInteractionActive = false;
                _interactionEpoch++;
                _signatureVersion++;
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
                ClearSessionChestPositionLocked();
                _sessionGeneration++;
                _chestMissingSince = 0;
                _lastScannedSignature = null;
                _currentSignature = null;
                _signatureSameSince = 0;
                _lastChestScanTick = 0;
                _sessionSettledChecked = false;
                _itemInteractionActive = false;
                _interactionEpoch++;
                _signatureVersion++;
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
            _stitcher.Reset();
            _lastStitchSignature = null;
            _chestPositions?.ClearLatest();
            _tracking?.ClearVisible();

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
            if (_itemInteractionActive)
            {
                SetMessage("正在拿放/输入数量，识别已暂停");
                return false;
            }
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
            long now = Environment.TickCount64;
            InventoryPanelKind panel = _scanner.DetectPanel(frame);
            // 弹窗可能遮住界面边框导致 DetectPanel 瞬时失败：上一帧仍在背包/储物箱界面时也要检测弹窗
            bool inPanelUi = panel != InventoryPanelKind.None ||
                (InventoryPanelKind)Volatile.Read(ref _panel) != InventoryPanelKind.None;
            bool interacting = inPanelUi && _scanner.DetectItemInteraction(frame);

            // 拿放中（数量输入弹窗打开）→ 暂停识别；弹窗关闭后重置稳定计时，等画面停稳再扫最终状态
            if (interacting)
            {
                if (!_itemInteractionActive)
                {
                    _itemInteractionActive = true;
                    lock (_sync)
                    {
                        _interactionEpoch++;
                        _signatureSameSince = now;
                        _lastScannedSignature = null;
                        _currentSignature = null;
                        _lastStitchSignature = null;
                    }
                }
            }
            else if (_itemInteractionActive)
            {
                _itemInteractionActive = false;
                lock (_sync)
                {
                    _interactionEpoch++;
                    _signatureSameSince = now;
                    _lastScannedSignature = null;
                    _currentSignature = null;
                    _lastStitchSignature = null;
                }
            }

            // 弹窗可能遮住界面边框导致 DetectPanel 瞬时失败：保持上一个界面类型，避免会话被误关
            if (interacting && panel == InventoryPanelKind.None)
            {
                InventoryPanelKind previous = (InventoryPanelKind)Volatile.Read(ref _panel);
                if (previous != InventoryPanelKind.None) panel = previous;
            }

            if (panel == InventoryPanelKind.None)
            {
                // 纯场景帧：压入短时历史缓存，供下一次打开储物箱时构建准星目标观察（不新建截图线程）
                _observationBuffer.Push(frame, lease.Sequence, lease.TimestampMs);
                UpdatePanel(InventoryPanelKind.None, 0, 0, frame.Width, frame.Height);
                UpdateChestSession(InventoryPanelKind.None);
                _tracking?.ClearVisible();
                return;
            }

            (int right, int top) = InventoryScanner.GetPanelAnchor(panel, frame);
            UpdatePanel(panel, right, top, frame.Width, frame.Height);
            bool chestReady = UpdateChestSession(panel);

            bool auto = _options.Current.AutoRecognize;
            bool warehouseMode = IsWarehouseMode;

            // 拿放交互期间：保持会话存活，但不喂拼接、不自动识别、不写日志
            if (interacting) return;

            // 仓库模式储物箱：必须已经拿到并绑定当前箱子的坐标，否则本帧不喂拼接、不识别，
            // 防止旧箱子的画面/坐标混进新箱子的识别。
            if (panel == InventoryPanelKind.Chest && warehouseMode && !chestReady) return;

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
                        _signatureVersion++;
                    }
                }

                // 仓库模式下的储物箱：把当前可见行拼进整箱网格（手动滚动时逐帧累积），等停稳后整箱识别一次
                if (panel == InventoryPanelKind.Chest && warehouseMode)
                {
                    // 阈值取 0.1% 采样点：数量数字变化只影响极少数采样点，也必须重新喂格子图
                    bool changed = _lastStitchSignature == null
                        || InventoryScanner.SignatureChangeRatio(_lastStitchSignature, signature) >= 0.001;
                    if (changed)
                    {
                        _stitcher.Feed(_scanner, frame);
                        _lastStitchSignature = signature;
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
        private bool UpdateChestSession(InventoryPanelKind panel)
        {
            if (panel == InventoryPanelKind.Chest && IsWarehouseMode)
            {
                // 仓库模式只走整箱识别与账本记录；清掉纯视觉物品追踪的旧高亮，避免干扰仓库识别
                _tracking?.ClearVisible();

                if (_chestPositions == null) return false;
                long now = Environment.TickCount64;
                bool hasSample = _chestPositions.TryGetLatest(now, out ChestPositionSample sample);
                if (!hasSample)
                {
                    int timeout;
                    lock (_sync) timeout = _sessionId == 0 ? 1600 : 600;
                    hasSample = _chestPositions.WaitForLatest(now, timeout, out sample);
                }
                if (!hasSample)
                {
                    // 插件已启用但尚未拿到当前箱子的坐标：不启动会话、不喂拼接、不识别
                    return false;
                }

                bool endedOld = false;
                int endedSession = 0;
                bool started = false;
                bool ready;
                List<string>? logs = null;
                lock (_sync)
                {
                    if (_cts == null || _disposed) return false;
                    // 面板曾离开储物箱超过 150ms 再回来：即使坐标相同也重开会话并清空拼接器，
                    // 避免上一个打开周期的残留行留在新会话里
                    bool reopenedAfterClose = _chestMissingSince != 0 && now - _chestMissingSince >= 150;
                    _chestMissingSince = 0;
                    _lastChestSamplePid = sample.ProcessId;

                    // 严格按坐标区分箱子：当前坐标与会话绑定的坐标不一致 → 立即结束旧会话并重开
                    bool coordinateChanged = _sessionId != 0 &&
                        (reopenedAfterClose ||
                         !_sessionHasChestPosition ||
                         _sessionChestX != sample.X ||
                         _sessionChestY != sample.Y ||
                         _sessionChestZ != sample.Z ||
                         (_sessionChestProcessId != 0 && sample.ProcessId != 0 &&
                          _sessionChestProcessId != sample.ProcessId));

                    if (coordinateChanged)
                    {
                        endedSession = _sessionId;
                        _sessionId = 0;
                        _chestId = 0;
                        _sessionMatch = null;
                        ClearSessionChestPositionLocked();
                        _sessionGeneration++;
                        _lastChestScanTick = 0;
                        _sessionSettledChecked = false;
                        _lastScannedSignature = null;
                        _currentSignature = null;
                        _signatureSameSince = now;
                        _signatureVersion++;
                        _panelOpenedTick = now;
                        _lastStitchSignature = null;
                        _stitcher.Reset();
                        endedOld = true;
                        logs = new List<string>();
                    }

                    if (_sessionId == 0)
                    {
                        logs ??= new List<string>();
                        StartChestSessionLocked(now, sample, logs);
                        started = _sessionId != 0;
                    }
                    ready = _sessionId != 0 && _sessionHasChestPosition;
                }

                if (endedOld && endedSession > 0)
                {
                    // 旧会话的物品只提交给旧箱子；新会话/拼接器从零开始
                    _ledger.EndChestSession(endedSession);
                    _log.Info("物品识别",
                        $"[ChestSwitch] 箱子坐标变化，结束旧会话 Session_{endedSession:000}，新坐标 ({sample.X},{sample.Y},{sample.Z})");
                }

                // 日志必须在锁外写：LogService 会同步切回 UI 线程，持锁写日志会与 UI 线程读取状态互相等待
                WriteLogs(logs);
                if (started || endedOld) RaiseStateChanged();
                return ready;
            }

            // 离开储物箱：立即清掉旧坐标样本，避免旧箱子坐标被下一个箱子复用
            int clearPid;
            lock (_sync)
            {
                clearPid = _sessionChestProcessId != 0 ? _sessionChestProcessId : _lastChestSamplePid;
                _lastChestSamplePid = 0;
            }
            if (clearPid > 0) _chestPositions?.Clear(clearPid);
            else _chestPositions?.ClearLatest();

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
                        ClearSessionChestPositionLocked();
                        _sessionGeneration++;
                        _chestMissingSince = 0;
                        _lastChestScanTick = 0;
                        _sessionSettledChecked = false;
                        _lastScannedSignature = null;
                        _currentSignature = null;
                        _signatureSameSince = 0;
                        _signatureVersion++;
                    }
                }
            }

            if (ended > 0)
            {
                _stitcher.Reset();
                _lastStitchSignature = null;
                _ledger.EndChestSession(ended);
                RaiseStateChanged();
            }
            return true;
        }

        private void ClearSessionChestPositionLocked()
        {
            _sessionHasChestPosition = false;
            _sessionChestX = 0;
            _sessionChestY = 0;
            _sessionChestZ = 0;
            _sessionChestProcessId = 0;
        }

        /// <summary>
        /// 开始一次储物箱打开会话（调用方已持有 _sync）：
        /// 分配 SessionId → 用打开前历史帧构建准星目标观察 → 视觉身份匹配 → 创建会话。
        /// 匹配结论只决定是否关联已有 ChestId；Uncertain 时 ChestId = 0（不合并、不进入已确认库存）。
        /// 注意：这里只把日志写入 logs 收集，由调用方在释放 _sync 后再真正输出（防止与 UI 线程死锁）。
        /// </summary>
        private void StartChestSessionLocked(long openTickMs, ChestPositionSample chestPosition, List<string> logs)
        {
            int sessionId = _ledger.AllocateSessionId();
            string observationId = $"Obs_{sessionId:0000}";
            PlayerCoordinateSnapshot? player = _coordinates?.GetFresh(CoordinateFreshMs);
            ChestTargetObservation observation = _observationBuffer.BuildObservation(observationId, DateTime.Now, openTickMs, player);
            observation.HasChestPosition = true;
            observation.ChestX = chestPosition.X;
            observation.ChestY = chestPosition.Y;
            observation.ChestZ = chestPosition.Z;

            ChestMatchResult match = _ledger.MatchChest(observation);
            int chestId = _ledger.BeginChestSession(sessionId, observation, match);

            _sessionId = sessionId;
            _chestId = chestId;
            _sessionMatch = match;
            _sessionHasChestPosition = true;
            _sessionChestX = chestPosition.X;
            _sessionChestY = chestPosition.Y;
            _sessionChestZ = chestPosition.Z;
            _sessionChestProcessId = chestPosition.ProcessId;
            _lastChestSamplePid = chestPosition.ProcessId;
            _sessionGeneration++;
            _lastChestScanTick = 0;
            _sessionSettledChecked = false;
            _stitcher.Reset();
            _lastStitchSignature = null;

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
            string chestPos = observation.HasChestPosition
                ? $"({observation.ChestX},{observation.ChestY},{observation.ChestZ})"
                : "-";
            string region = observation.RegionWidth > 0
                ? $"{observation.RegionX},{observation.RegionY},{observation.RegionWidth},{observation.RegionHeight}"
                : "-";
            return
                $"[ChestObservation] Session=Session_{sessionId:000} Obs={observation.ObservationId} Frames={observation.SampleFrames} " +
                $"Confidence={observation.Confidence:0.00} TargetRegion={region} Player={player} ChestPos={chestPos} " +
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
                        _signatureVersion++;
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

                // 数量输入弹窗打开 / 正在拿放：本次识别取消，不产生中间状态日志
                if (_itemInteractionActive || _scanner.DetectItemInteraction(lease.Image))
                {
                    SetMessage("正在拿放/输入数量，识别已暂停");
                    return;
                }

                bool warehouseMode = IsWarehouseMode;

                // 记录本帧签名 + 取当前会话（储物箱会话兜底：若 Tick 尚未建立则在此建立）
                byte[] signature = _scanner.ComputeSignature(lease.Image, panel);
                int sessionId = 0;
                int chestId = 0;
                int sessionGeneration = 0;
                bool sessionHasPosition = false;
                int sessionX = 0, sessionY = 0, sessionZ = 0, sessionPid = 0;
                int interactionEpoch;
                int signatureVersion;
                var startLogs = new List<string>();
                lock (_sync)
                {
                    _lastScannedSignature = signature;
                    interactionEpoch = _interactionEpoch;
                    signatureVersion = _signatureVersion;
                    if (warehouseMode && panel == InventoryPanelKind.Chest &&
                        _sessionId == 0 && _cts != null && !_disposed &&
                        _chestPositions?.TryGetLatest(Environment.TickCount64, out ChestPositionSample latestPos) == true)
                    {
                        StartChestSessionLocked(Environment.TickCount64, latestPos, startLogs);
                    }
                    if (warehouseMode)
                    {
                        sessionId = _sessionId;
                        chestId = _chestId;
                        sessionGeneration = _sessionGeneration;
                        sessionHasPosition = _sessionHasChestPosition;
                        sessionX = _sessionChestX;
                        sessionY = _sessionChestY;
                        sessionZ = _sessionChestZ;
                        sessionPid = _sessionChestProcessId;
                    }
                }
                WriteLogs(startLogs);

                // 仓库模式储物箱：没有绑定坐标 / 当前坐标与会话坐标不一致，一律不识别，防止串箱
                if (warehouseMode && panel == InventoryPanelKind.Chest)
                {
                    bool positionMatches = sessionId > 0 && sessionHasPosition &&
                        _chestPositions != null &&
                        _chestPositions.TryGetLatest(Environment.TickCount64, out ChestPositionSample currentPos) &&
                        currentPos.X == sessionX && currentPos.Y == sessionY && currentPos.Z == sessionZ &&
                        (sessionPid == 0 || currentPos.ProcessId == 0 || currentPos.ProcessId == sessionPid);
                    if (!positionMatches)
                    {
                        SetMessage("等待当前箱子坐标，识别已取消");
                        return;
                    }
                }

                InventoryScanResult result;
                bool itemChanged = false;
                if (warehouseMode)
                {
                    if (panel == InventoryPanelKind.Chest)
                    {
                        // 仓库模式储物箱：只识别拼接好的整箱网格（每格一次，避免逐屏重复计数）
                        ChestStitchedSnapshot snapshot = _stitcher.SnapshotForRecognition();
                        try
                        {
                            if (snapshot.HasAnyCell)
                            {
                                result = _scanner.ScanStitchedChest(snapshot.Cells, snapshot.IsFullGrid, DateTime.Now);
                                if (_options.Current.DebugMode && _debugExporter != null)
                                    _debugExporter.Export(snapshot, result, lease.Image, chestId, sessionId);
                            }
                            else
                            {
                                result = _scanner.Scan(lease.Image, panel);
                            }
                        }
                        finally
                        {
                            snapshot.DisposeImages();
                        }
                    }
                    else
                    {
                        result = _scanner.Scan(lease.Image, panel);
                    }

                    // 识别期间用户可能已经切换/关闭箱子、打开数量弹窗或继续拿放：结果必须仍属于同一会话、同一坐标、
                    // 同一画面版本才允许写入，否则丢弃，避免把中间状态记进物品变化日志。
                    bool resultStale;
                    lock (_sync)
                    {
                        resultStale = _itemInteractionActive ||
                            _interactionEpoch != interactionEpoch ||
                            _signatureVersion != signatureVersion;
                    }
                    if (!resultStale && _scanner.DetectItemInteraction(lease.Image)) resultStale = true;

                    if (!resultStale && warehouseMode && panel == InventoryPanelKind.Chest)
                    {
                        bool stillValid;
                        lock (_sync)
                        {
                            stillValid = _sessionId == sessionId && _chestId == chestId &&
                                _sessionGeneration == sessionGeneration &&
                                _sessionHasChestPosition &&
                                _sessionChestX == sessionX && _sessionChestY == sessionY && _sessionChestZ == sessionZ &&
                                (_sessionChestProcessId == 0 || sessionPid == 0 || _sessionChestProcessId == sessionPid);
                        }
                        if (stillValid && _chestPositions != null)
                        {
                            stillValid = _chestPositions.TryGetLatest(Environment.TickCount64, out ChestPositionSample currentPos) &&
                                currentPos.X == sessionX && currentPos.Y == sessionY && currentPos.Z == sessionZ &&
                                (sessionPid == 0 || currentPos.ProcessId == 0 || currentPos.ProcessId == sessionPid);
                        }
                        if (!stillValid)
                        {
                            SetMessage("箱子已切换或关闭，本次识别结果已丢弃");
                            _log.Info("物品识别",
                                $"[ChestSwitch] 丢弃过期识别结果 Session=Session_{sessionId:000} ChestId={(chestId > 0 ? $"Chest_{chestId:000}" : "-")}");
                            return;
                        }
                    }

                    if (resultStale)
                    {
                        SetMessage("画面/拿放状态已变化，本次识别结果已丢弃");
                        return;
                    }

                    itemChanged = _ledger.ApplySessionScan(sessionId, result);

                    if (panel == InventoryPanelKind.Chest)
                    {
                        lock (_sync)
                        {
                            if (_sessionId == sessionId && _sessionGeneration == sessionGeneration)
                            {
                                _lastChestScanTick = Environment.TickCount64;
                                _sessionSettledChecked = false;
                            }
                        }
                    }
                }
                else
                {
                    // 纯视觉模式：仓库系统停用，不分配箱号、不写仓库账本，只刷新物品追踪与画面高亮
                    result = _scanner.Scan(lease.Image, panel);
                    _tracking?.UpdateVisibleScan(panel, result, lease.Image.Width, lease.Image.Height);
                }

                int kinds;
                int total;
                CountResult(result, out kinds, out total);

                string label;
                if (!warehouseMode)
                {
                    int matched = result.Grids.SelectMany(g => g.Cells)
                        .Count(c => c.Status is InventoryCellStatus.Ok or InventoryCellStatus.Alias &&
                                    !string.IsNullOrEmpty(c.CanonicalName) &&
                                    _tracking?.IsTracked(c.CanonicalName) == true);
                    label = $"物品追踪（纯视觉，命中需求材料 {matched} 格）";
                }
                else
                {
                    label = panel == InventoryPanelKind.Chest
                        ? (chestId > 0 ? $"储物箱 #{chestId}" : "储物箱（身份待确认）")
                        : "背包";
                }
                string msg = $"{(notify ? "识别完成" : "自动识别")}（{label}）：{kinds} 种，共 {total} 件，耗时 {sw.ElapsedMilliseconds} ms";
                if (result.UnknownCells > 0) msg += $"，未识别 {result.UnknownCells} 格";
                if (result.CoveredCells > 0) msg += $"，遮挡跳过 {result.CoveredCells} 格";

                SetMessage(msg);
                // 仓库模式：日志只记录物品变化（由账本写入 [物品变化]），没有变化的扫描不刷识别日志；
                // 调试模式 / 手动识别 / 纯视觉追踪仍保留完整识别日志。
                bool shouldLog = notify || !warehouseMode || itemChanged || _options.Current.DebugMode;
                if (shouldLog) _log.Info("物品识别", msg);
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
            _stitcher.Dispose();
            _atlas.Dispose();
        }
    }
}
