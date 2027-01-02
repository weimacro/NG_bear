using NG_bear.core.Logging;
using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace NG_bear.core.Inventory
{
    /// <summary>储物箱里一行（4 列）的格 token：E 空 / ? 未识别 / C 遮挡 / I|规范贴图名|数量 已识别堆叠。</summary>
    public sealed class InventoryChestRow
    {
        public List<string> Tokens { get; set; } = new();
    }

    /// <summary>
    /// 一个储物箱（永久身份 ChestId）。Rows 是该箱子「最近一次已确认的完整库存快照」；
    /// 没有视觉参考的旧数据标记为 legacy（IdentityState = "legacy"），不参与自动匹配，也不会被自动合并。
    /// </summary>
    public sealed class InventoryChestRecord
    {
        public int Id { get; set; }
        public string Label { get; set; } = "储物箱";
        public DateTime FirstSeenAt { get; set; }
        /// <summary>最近一次确认快照的时间。</summary>
        public DateTime UpdatedAt { get; set; }
        /// <summary>身份来源：visual = 由视觉观察创建/匹配；legacy = 旧版本数据，待关联。</summary>
        public string IdentityState { get; set; } = "legacy";
        /// <summary>视觉身份参考（最近一次匹配到该箱子的打开前目标观察）。</summary>
        public ChestTargetObservation? IdentityReference { get; set; }
        /// <summary>是否已有已确认的完整快照（新建但尚未确认的箱子不参与已确认库存）。</summary>
        public bool HasConfirmedSnapshot { get; set; } = true;
        public List<InventoryChestRow> Rows { get; set; } = new();
    }

    /// <summary>
    /// 待确认观察：身份不确定（Uncertain）或快照不完整（IncompleteSnapshot）的打开会话记录。
    /// 不参与已确认库存总量，等待后续再次观察时重新匹配/确认。
    /// </summary>
    public sealed class InventoryPendingObservation
    {
        public string ObservationId { get; set; } = "";
        public int SessionId { get; set; }
        /// <summary>已确认身份时对应的箱子编号；身份不确定时为 0。</summary>
        public int ChestId { get; set; }
        public DateTime ObservedAt { get; set; }
        /// <summary>未确认原因（如 InsufficientVisualEvidence / TargetNotStable / IncompleteSnapshot）。</summary>
        public string Reason { get; set; } = "";
        public List<int> CandidateChestIds { get; set; } = new();
        public ChestTargetObservation? Target { get; set; }
        public List<InventoryChestRow> Rows { get; set; } = new();
        public bool RowsComplete { get; set; }
    }

    /// <summary>
    /// 清单日志的一条记录：仓库（已确认库存）某物品的一次增加 / 减少。
    /// Delta &gt; 0 为增加，Delta &lt; 0 为减少；TotalAfter 为变动后该物品的已确认总数。
    /// </summary>
    public sealed class InventoryJournalEntry
    {
        public DateTime Timestamp { get; set; }
        public string CanonicalName { get; set; } = "";
        public int Delta { get; set; }
        public int TotalAfter { get; set; }
        public string Source { get; set; } = "";
    }

    /// <summary>清单日志的展示条目（已解析中文名）。</summary>
    public sealed class InventoryJournalSummary
    {
        public DateTime Timestamp { get; init; }
        public string CanonicalName { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public int Delta { get; init; }
        public int TotalAfter { get; init; }
        public string Source { get; init; } = "";
    }

    /// <summary>
    /// 账本文件结构（v5）：
    ///   · Bag：背包最近一次快照（覆盖）；
    ///   · Chests：按 ChestId 保存的箱子，每个箱子一份已确认库存快照 + 视觉身份参考；
    ///   · PendingObservations：身份不确定 / 快照不完整的会话观察（不进入已确认库存）；
    ///   · Journal：清单日志（仓库物品增加 / 减少记录，带日期）；
    ///   · ItemUpdatedAt：各物品最近一次库存变动时间（按最新排序用）；
    ///   · NextChestId / NextSessionId：编号计数器。
    /// </summary>
    public sealed class InventoryLedgerData
    {
        /// <summary>数据版本：0 = 旧版本（无版本字段 / 迁移前），保存时统一写为当前版本。</summary>
        public int SchemaVersion { get; set; }

        public InventorySourceSnapshot? Bag { get; set; }
        public List<InventoryChestRecord> Chests { get; set; } = new();
        public List<InventoryPendingObservation> PendingObservations { get; set; } = new();
        public List<InventoryJournalEntry> Journal { get; set; } = new();
        public Dictionary<string, DateTime> ItemUpdatedAt { get; set; } = new(StringComparer.Ordinal);
        public int NextChestId { get; set; } = 1;
        public int NextSessionId { get; set; } = 1;

        /// <summary>旧格式（v2 及更早：无箱号的储物箱批次）仅用于读入迁移，保存时不再写出。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<InventorySourceSnapshot>? ChestBatches { get; set; }

        /// <summary>旧格式（v1：按来源覆盖的快照）仅用于读入迁移，保存时不再写出。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, InventorySourceSnapshot>? Sources { get; set; }
    }

    /// <summary>某个来源的汇总信息（用于界面显示「背包 · 12:00 已扫描」）。</summary>
    public sealed class InventorySourceSummary
    {
        public string Key { get; init; } = "";
        public string Label { get; init; } = "";
        public DateTime ScannedAt { get; init; }
        public int TotalQuantity { get; init; }
        public int StackCount { get; init; }
        /// <summary>累加批次数量（储物箱 = 已确认箱子数；背包固定为 0）。</summary>
        public int BatchCount { get; init; }
    }

    /// <summary>单个储物箱（某个 ChestId）的已确认汇总。</summary>
    public sealed class InventoryChestSummary
    {
        public int Id { get; init; }
        public int TotalQuantity { get; init; }
        public int StackCount { get; init; }
        public DateTime UpdatedAt { get; init; }
        public string IdentityState { get; init; } = "visual";
    }

    /// <summary>一条待确认观察的汇总（用于界面提示）。</summary>
    public sealed class InventoryPendingSummary
    {
        public string ObservationId { get; init; } = "";
        public int SessionId { get; init; }
        public int ChestId { get; init; }
        public string Reason { get; init; } = "";
        public DateTime ObservedAt { get; init; }
        public int TotalQuantity { get; init; }
        public int StackCount { get; init; }
        public bool RowsComplete { get; init; }
        public IReadOnlyList<int> CandidateChestIds { get; init; } = Array.Empty<int>();
    }

    /// <summary>物品清单的完整汇总结果（已确认库存；待确认观察单独列出）。</summary>
    public sealed class InventoryLedgerSummary
    {
        public IReadOnlyList<InventoryLedgerRow> Rows { get; init; } = Array.Empty<InventoryLedgerRow>();
        public IReadOnlyList<InventorySourceSummary> Sources { get; init; } = Array.Empty<InventorySourceSummary>();
        public IReadOnlyList<InventoryChestSummary> Chests { get; init; } = Array.Empty<InventoryChestSummary>();
        public IReadOnlyList<InventoryPendingSummary> Pending { get; init; } = Array.Empty<InventoryPendingSummary>();
        /// <summary>清单日志（最新在上）：仓库物品增加 / 减少记录。</summary>
        public IReadOnlyList<InventoryJournalSummary> Journal { get; init; } = Array.Empty<InventoryJournalSummary>();
        public int PendingTotalQuantity { get; init; }
        public int TotalQuantity { get; init; }
        public int TotalKinds { get; init; }
    }

    /// <summary>
    /// 物品账本（初版仓库系统 + 箱子视觉身份）。
    ///
    /// 概念拆分：
    ///   · SessionId：一次打开储物箱的观察会话（每次打开都新分配，独立保存，不直接当永久身份）；
    ///   · ChestId：实际储物箱的永久身份。会话打开时由 <see cref="ChestIdentityMatcher"/> 基于视觉证据判定
    ///     Matched（关联已有 ChestId）/ NewChest（新建 ChestId）/ Uncertain（待确认观察，不合并、不进入已确认库存）。
    ///
    /// 库存统计基于「每个 ChestId 的最近一次完整快照」：
    ///   · 完整快照（看到箱底空行，或干净的空箱画面）覆盖旧快照——旧物品不重复累计、空格子清除旧物品；
    ///   · 不完整快照不覆盖已确认库存，保存为待确认观察；
    ///   · 身份不确定的会话不修改任何已有箱子，保存为待确认观察；
    ///   · 物品转移/数量变化在重新观察到完整快照后自然反映（A 减 B 增，总库存不虚增）。
    /// </summary>
    public sealed class InventoryLedger
    {
        public const string BagSource = "bag";
        public const string ChestSource = "chest";
        public const int CurrentSchemaVersion = 5;
        public const int MaxPendingObservations = 30;
        public const int MaxJournalEntries = 500;

        private const string TokenEmpty = "E";
        private const string TokenUnknown = "?";
        private const string TokenCovered = "C";
        private const string ItemPrefix = "I|";

        private readonly string _path;
        private readonly ILogService _log;
        private readonly InventoryCatalog _catalog;
        private readonly object _sync = new();
        private InventoryLedgerData _data = new();
        private readonly Dictionary<int, ActiveChestSession> _activeSessions = new();

        public InventoryLedger(string path, InventoryCatalog catalog, ILogService log)
        {
            _path = path;
            _catalog = catalog;
            _log = log;
            Load();
        }

        /// <summary>账本内容变化（可能在后台线程触发，界面自行切回 UI 线程）。</summary>
        public event Action? Changed;

        // ===== 会话 API =====

        /// <summary>分配一个新的打开会话编号（每次检测到储物箱界面调用一次）。</summary>
        public int AllocateSessionId()
        {
            int id;
            string? saveError;
            lock (_sync)
            {
                if (_data.NextSessionId < 1) _data.NextSessionId = 1;
                id = _data.NextSessionId;
                _data.NextSessionId = id + 1;
                saveError = SaveLocked();
            }
            LogIfError(saveError);
            return id;
        }

        /// <summary>用打开前目标观察匹配已有箱子的视觉身份（只读，不修改账本）。</summary>
        public ChestMatchResult MatchChest(ChestTargetObservation? observation)
        {
            lock (_sync)
            {
                return ChestIdentityMatcher.Match(observation, _data.Chests);
            }
        }

        /// <summary>
        /// 打开一次储物箱会话：按匹配置信结论关联已有 ChestId / 新建 ChestId / 记为不确定。
        /// 返回本次会话对应的箱子编号（ChestId）；身份不确定时返回 0。
        /// </summary>
        public int BeginChestSession(int sessionId, ChestTargetObservation observation, ChestMatchResult match)
        {
            if (sessionId <= 0 || observation == null || match == null) return 0;

            int chestId = 0;
            string? saveError = null;
            lock (_sync)
            {
                DateTime now = observation.Timestamp == default ? DateTime.Now : observation.Timestamp;

                if (match.Outcome == ChestMatchOutcome.Matched)
                {
                    InventoryChestRecord? chest = FindChestLocked(match.ChestId);
                    if (chest != null)
                    {
                        chestId = chest.Id;
                        // 匹配成功：刷新该箱子的视觉参考，保留已确认快照不动；
                        // 仅按位置匹配、没有可用视觉观察时保留原有视觉参考
                        if (observation.IsUsable)
                            chest.IdentityReference = observation.Clone();
                        chest.IdentityState = "visual";
                    }
                    else
                    {
                        match = new ChestMatchResult
                        {
                            Outcome = ChestMatchOutcome.Uncertain,
                            Reason = "MatchedChestMissing",
                            Evidence = match.Evidence,
                            Candidates = new[] { match.ChestId },
                        };
                    }
                }
                else if (match.Outcome == ChestMatchOutcome.NewChest)
                {
                    chestId = AllocateChestIdLocked();
                    _data.Chests.Add(new InventoryChestRecord
                    {
                        Id = chestId,
                        Label = "储物箱",
                        FirstSeenAt = now,
                        UpdatedAt = now,
                        IdentityState = "visual",
                        IdentityReference = observation.Clone(),
                        HasConfirmedSnapshot = false,
                        Rows = new List<InventoryChestRow>(),
                    });
                }

                _activeSessions[sessionId] = new ActiveChestSession
                {
                    SessionId = sessionId,
                    Observation = observation.Clone(),
                    Outcome = match.Outcome,
                    ChestId = chestId,
                    MatchReason = match.Reason,
                    MatchEvidence = match.Evidence,
                    MatchConfidence = match.Confidence,
                    Candidates = match.Candidates,
                    StartedAt = now,
                };
                saveError = SaveLocked();
            }

            // 日志 / 事件必须在锁外执行：LogService 会同步切回 UI 线程，持锁调用会与 UI 线程读取账本/状态互相等待
            LogIfError(saveError);
            Changed?.Invoke();
            return chestId;
        }

        /// <summary>
        /// 写入会话期间的一次扫描：背包网格覆盖为当前快照；储物箱网格合并到该会话的行序列，
        /// 若身份已确认且行序列已完整则立即覆盖为该 ChestId 的已确认快照。
        /// </summary>
        public bool ApplySessionScan(int sessionId, InventoryScanResult result)
        {
            if (result == null) return false;

            bool changed = false;
            bool itemChanged = false;
            var infoLogs = new List<string>();
            string? saveError = null;
            lock (_sync)
            {
                ActiveChestSession? session = null;
                if (sessionId > 0) _activeSessions.TryGetValue(sessionId, out session);

                foreach (InventoryGridScan grid in result.Grids)
                {
                    if (string.IsNullOrEmpty(grid.SourceKey)) continue;

                    if (string.Equals(grid.SourceKey, ChestSource, StringComparison.OrdinalIgnoreCase))
                    {
                        if (session == null) continue;
                        List<List<string>> rows = BuildRowTokens(grid);
                        if (rows.Count == 0) continue;

                        if (grid.ReplaceRows)
                        {
                            // 整箱拼接网格：行列是箱内绝对位置，直接替换会话行，不做跨屏行合并
                            session.Rows = rows;
                            session.FullGrid |= grid.IsFullGrid;
                        }
                        else
                        {
                            MergeRows(session.Rows, rows);
                        }
                        session.HasScan = true;
                        session.RowsVersion++;
                        session.LastScanAt = result.ScannedAt;
                        changed = true;
                        // 长线扫描：只有扫到箱底空行的完整画面才立即提交；其余情况等「画面停稳」或「关闭箱子」时默认完成
                        if (TryCommitOnCompleteLocked(session, result.ScannedAt, infoLogs)) itemChanged = true;
                        continue;
                    }

                    Dictionary<string, int> beforeBag = ComputeConfirmedTotalsLocked();
                    _data.Bag = BuildBagSnapshot(grid, result.ScannedAt);
                    List<string> deltaLogs = RecordInventoryDeltaLocked(beforeBag, result.ScannedAt, "背包");
                    if (deltaLogs.Count > 0)
                    {
                        itemChanged = true;
                        infoLogs.AddRange(deltaLogs);
                    }
                    changed = true;
                }

                if (changed) saveError = SaveLocked();
            }

            // 日志 / 事件在锁外执行，避免与 UI 线程（LogService 同步 Invoke / 账本读取）死锁
            foreach (string line in infoLogs) _log.Info("物品识别", line);
            LogIfError(saveError);
            if (changed) Changed?.Invoke();
            return itemChanged;
        }

        /// <summary>
        /// 长线扫描 - 画面停稳后默认完成：储物箱仍打开且画面停止变化达到空余时长后由服务调用，
        /// 把会话当前已累计的行序列（跨滚动合并）直接提交为该箱子的已确认快照。
        /// 身份不确定（Uncertain）的会话不提交；返回是否发生了新的提交。
        /// </summary>
        public bool TryCommitSessionProgress(int sessionId, DateTime when, string reason)
        {
            if (sessionId <= 0) return false;

            bool committed = false;
            var infoLogs = new List<string>();
            string? saveError = null;
            lock (_sync)
            {
                if (!_activeSessions.TryGetValue(sessionId, out ActiveChestSession? session)) return false;
                if (session.Outcome == ChestMatchOutcome.Uncertain) return false;
                if (!session.HasScan || session.CommittedVersion == session.RowsVersion) return false;
                if (!CanCommitRows(session.Rows)) return false;

                if (CommitSessionRowsLocked(session, when, reason.Length > 0 ? reason : "ScanSettled", infoLogs, out _))
                {
                    committed = true;
                    saveError = SaveLocked();
                }
            }

            if (committed)
            {
                foreach (string line in infoLogs) _log.Info("物品识别", line);
                LogIfError(saveError);
                Changed?.Invoke();
            }
            return committed;
        }

        /// <summary>
        /// 结束一次储物箱会话（关闭箱子 / 停止功能）：
        ///   · 已确认身份（Matched / NewChest）且扫过 → 未提交的行序列默认扫描完成，直接提交（长线扫描）；
        ///   · 身份不确定（Uncertain）→ 写入待确认观察记录（不污染已确认库存）；
        ///   · 未发生任何有效扫描 → 仅记日志，不产生待确认噪音。
        /// </summary>
        public void EndChestSession(int sessionId)
        {
            if (sessionId <= 0) return;

            string? logLine = null;
            var infoLogs = new List<string>();
            string? saveError = null;
            lock (_sync)
            {
                if (!_activeSessions.Remove(sessionId, out ActiveChestSession? session)) return;

                if (session.Outcome == ChestMatchOutcome.Uncertain)
                {
                    string reason = DetermineUncommittedReason(session);
                    UpsertPendingObservationLocked(session, reason);
                    logLine = FormatChestLog(session, updated: false, reason: reason);
                }
                else
                {
                    bool dirty = session.HasScan && session.CommittedVersion != session.RowsVersion && CanCommitRows(session.Rows);
                    bool committedNow = dirty && CommitSessionRowsLocked(session,
                        session.LastScanAt != default ? session.LastScanAt : session.StartedAt, "SessionClosed", infoLogs, out _);

                    if (committedNow)
                    {
                        // 提交日志已由 CommitSessionRowsLocked 写入 infoLogs，这里不再重复
                    }
                    else if (session.HasScan && session.CommittedVersion == session.RowsVersion)
                    {
                        // 本次打开已提交过：物品变化日志已在提交时写入，关闭时不再重复记录无变化日志
                    }
                    else
                    {
                        // 没扫过 / 没有可用内容：不提交也不产生待确认记录
                        logLine = FormatChestLog(session, updated: false, reason: "NoScanObserved");
                    }
                }
                saveError = SaveLocked();
            }

            foreach (string line in infoLogs) _log.Info("物品识别", line);
            if (logLine != null) _log.Info("物品识别", logLine);
            LogIfError(saveError);
            Changed?.Invoke();
        }

        /// <summary>清空全部库存与待确认观察（编号计数也重新开始）。</summary>
        public void Clear()
        {
            string? saveError;
            lock (_sync)
            {
                _data = new InventoryLedgerData();
                _activeSessions.Clear();
                saveError = SaveLocked();
            }

            LogIfError(saveError);
            Changed?.Invoke();
        }

        /// <summary>
        /// 手动确认一条待确认观察（界面「确认入库」）：
        ///   chestId &gt; 0 → 归入该已有箱子（用本次观察的内容覆盖其快照）；
        ///   chestId &lt;= 0 → 新建一个箱子并写入快照。
        /// 返回写入的箱子编号；观察不存在或没有可提交物品时返回 0。
        /// </summary>
        public int ConfirmPendingObservation(string observationId, int chestId)
        {
            if (string.IsNullOrEmpty(observationId)) return 0;

            int resultChestId = 0;
            string? logLine = null;
            List<string> deltaLogLines = new();
            string? saveError = null;
            lock (_sync)
            {
                InventoryPendingObservation? pending = _data.PendingObservations
                    .FirstOrDefault(p => p != null && p.ObservationId == observationId);
                if (pending == null) return 0;

                List<List<string>> rows = RowsToTokenLists(pending.Rows);
                if (rows.Count == 0 || !rows.Any(RowHasItem)) return 0;

                DateTime when = pending.ObservedAt == default ? DateTime.Now : pending.ObservedAt;
                Dictionary<string, int> beforeTotals = ComputeConfirmedTotalsLocked();
                InventoryChestRecord? chest = chestId > 0 ? FindChestLocked(chestId) : null;
                if (chest == null)
                {
                    chestId = AllocateChestIdLocked();
                    chest = new InventoryChestRecord
                    {
                        Id = chestId,
                        Label = "储物箱",
                        FirstSeenAt = when,
                        UpdatedAt = when,
                        IdentityState = pending.Target != null && pending.Target.IsUsable ? "visual" : "legacy",
                        IdentityReference = pending.Target != null && pending.Target.IsUsable ? pending.Target.Clone() : null,
                        HasConfirmedSnapshot = false,
                        Rows = new List<InventoryChestRow>(),
                    };
                    _data.Chests.Add(chest);
                }

                List<List<string>> committed = InheritDirtyTokens(rows, RowsToTokenLists(chest.Rows));
                chest.Rows = ToRowModels(committed);
                chest.HasConfirmedSnapshot = true;
                chest.UpdatedAt = when;
                if (string.IsNullOrEmpty(chest.IdentityReference?.TargetFeatures) || chest.IdentityState != "visual")
                {
                    if (pending.Target != null && pending.Target.IsUsable)
                    {
                        chest.IdentityState = "visual";
                        chest.IdentityReference ??= pending.Target.Clone();
                    }
                }

                List<string> deltaLogs = RecordInventoryDeltaLocked(beforeTotals, when, $"储物箱 #{chest.Id} · 手动确认");
                _data.PendingObservations.Remove(pending);
                resultChestId = chestId;
                saveError = SaveLocked();
                if (deltaLogs.Count > 0)
                {
                    logLine = $"[ChestRecognition] Observation={pending.ObservationId} Session=Session_{pending.SessionId:000} " +
                              $"Match=ManualConfirm ChestId=Chest_{resultChestId:000} Evidence=ManualConfirm Confidence=1.00 " +
                              $"Candidates={resultChestId} InventoryUpdated=true Reason=ManualConfirm";
                }
                deltaLogLines = deltaLogs;
            }

            foreach (string line in deltaLogLines) _log.Info("物品识别", line);
            if (logLine != null) _log.Info("物品识别", logLine);
            LogIfError(saveError);
            Changed?.Invoke();
            return resultChestId;
        }

        /// <summary>忽略（删除）一条待确认观察（界面「忽略」）。</summary>
        public bool DismissPendingObservation(string observationId)
        {
            if (string.IsNullOrEmpty(observationId)) return false;

            string? saveError;
            lock (_sync)
            {
                if (_data.PendingObservations.RemoveAll(p => p != null && p.ObservationId == observationId) == 0)
                    return false;
                saveError = SaveLocked();
            }

            LogIfError(saveError);
            Changed?.Invoke();
            return true;
        }

        /// <summary>把当前账本汇总成可直接展示的清单（已确认库存 + 待确认观察）。</summary>
        public InventoryLedgerSummary Summarize()
        {
            lock (_sync)
            {
                return BuildSummaryLocked();
            }
        }

        // ===== 会话内部逻辑 =====

        private sealed class ActiveChestSession
        {
            public int SessionId;
            public ChestTargetObservation Observation = new();
            public ChestMatchOutcome Outcome;
            public int ChestId;
            public string MatchReason = "";
            public string MatchEvidence = "";
            public double MatchConfidence;
            public IReadOnlyList<int> Candidates = Array.Empty<int>();
            public DateTime StartedAt;
            public DateTime LastScanAt;
            public List<List<string>> Rows = new();
            public bool HasScan;
            /// <summary>已经拼齐整箱 30 格：末行即使有物品也视为完整快照。</summary>
            public bool FullGrid;
            /// <summary>行序列版本：每次扫描合并 +1，用于判断是否有尚未提交的内容。</summary>
            public int RowsVersion;
            /// <summary>已提交到已确认快照的行序列版本。</summary>
            public int CommittedVersion;
        }

        private int AllocateChestIdLocked()
        {
            if (_data.NextChestId < 1) _data.NextChestId = 1;
            int id = _data.NextChestId;
            _data.NextChestId = id + 1;
            return id;
        }

        private InventoryChestRecord? FindChestLocked(int chestId)
        {
            foreach (InventoryChestRecord chest in _data.Chests)
            {
                if (chest != null && chest.Id == chestId) return chest;
            }
            return null;
        }

        private InventorySourceSnapshot BuildBagSnapshot(InventoryGridScan grid, DateTime scannedAt)
        {
            var snapshot = new InventorySourceSnapshot
            {
                Label = grid.SourceLabel,
                ScannedAt = scannedAt,
            };

            foreach (InventoryCellResult cell in grid.Cells)
            {
                if (cell.Status is not (InventoryCellStatus.Ok or InventoryCellStatus.Alias)) continue;
                if (!cell.Quantity.HasValue) continue;
                if (string.IsNullOrEmpty(cell.CanonicalName)) continue;

                snapshot.Stacks.Add(new InventoryStackEntry
                {
                    Name = cell.CanonicalName,
                    Row = cell.Row,
                    Col = cell.Col,
                    Quantity = cell.Quantity.Value,
                });
            }
            return snapshot;
        }

        /// <summary>
        /// 扫描时若身份已确认且行序列已完整（看到箱底空行），立即提交覆盖该箱子的已确认库存；
        /// 其余情况不中途提交（长线扫描等待停稳 / 关闭箱子时默认完成），也不在中途产生待确认噪音。
        /// </summary>
        private bool TryCommitOnCompleteLocked(ActiveChestSession session, DateTime scannedAt, List<string> logs)
        {
            if (session.Outcome == ChestMatchOutcome.Uncertain) return false;
            if (session.ChestId <= 0) return false;
            if (!session.FullGrid && !IsCompleteSnapshot(session.Rows)) return false;
            return CommitSessionRowsLocked(session, scannedAt, "SnapshotCommitted", logs, out bool itemChanged) && itemChanged;
        }

        private static bool CanCommitRows(List<List<string>> rows)
        {
            if (rows == null || rows.Count == 0) return false;
            return rows.Any(RowHasItem) || IsCompleteSnapshotTokens(rows);
        }

        /// <summary>把会话当前累计行序列写入对应箱子的已确认快照（覆盖旧快照，遮挡/未识别格继承旧值）。</summary>
        private bool CommitSessionRowsLocked(ActiveChestSession session, DateTime when, string reason, List<string> logs, out bool itemChanged)
        {
            itemChanged = false;
            if (session.Outcome == ChestMatchOutcome.Uncertain) return false;
            if (session.ChestId <= 0) return false;

            InventoryChestRecord? chest = FindChestLocked(session.ChestId);
            if (chest == null) return false;

            // 遮挡 / 未识别格子继承同位置旧快照的确定值，避免临时遮挡抹掉旧物品；干净空格（E）正常清除旧物品
            List<List<string>> previous = RowsToTokenLists(chest.Rows);
            List<List<string>> committed = InheritDirtyTokens(session.Rows, previous);

            Dictionary<string, int> beforeTotals = ComputeConfirmedTotalsLocked();
            chest.Rows = ToRowModels(committed);
            chest.HasConfirmedSnapshot = true;
            chest.IdentityState = "visual";
            chest.IdentityReference = session.Observation.Clone();
            chest.UpdatedAt = when;
            session.CommittedVersion = session.RowsVersion;
            List<string> deltaLogs = RecordInventoryDeltaLocked(beforeTotals, when, $"储物箱 #{chest.Id}");
            if (deltaLogs.Count > 0)
            {
                itemChanged = true;
                logs.AddRange(deltaLogs);
            }

            // 已确认提交：该箱子的待确认观察（含本会话之前的）已被快照取代
            _data.PendingObservations.RemoveAll(p => p != null && (p.ChestId == session.ChestId || p.SessionId == session.SessionId));
            // 日志只记录物品变化：没有实际增减时不再写「InventoryUpdated=true」的识别日志
            if (itemChanged) logs.Add(FormatChestLog(session, updated: true, reason: reason));
            return true;
        }

        private void RemovePendingForSessionLocked(int sessionId)
        {
            for (int i = _data.PendingObservations.Count - 1; i >= 0; i--)
            {
                if (_data.PendingObservations[i]?.SessionId == sessionId)
                    _data.PendingObservations.RemoveAt(i);
            }
        }

        private static string DetermineUncommittedReason(ActiveChestSession session)
        {
            if (session.Outcome == ChestMatchOutcome.Uncertain)
                return session.MatchReason.Length > 0 ? session.MatchReason : "UncertainIdentity";
            if (!session.HasScan) return "NoScanObserved";
            if (session.ChestId <= 0) return "ChestMissing";
            return "IncompleteSnapshot";
        }

        private void UpsertPendingObservationLocked(ActiveChestSession session, string reason)
        {
            int knownChestId = session.Outcome == ChestMatchOutcome.Uncertain ? 0 : session.ChestId;
            if (knownChestId > 0)
            {
                // 已确认身份的箱子只保留最新一条待确认观察（多次不完整观察不重复占位）
                _data.PendingObservations.RemoveAll(p =>
                    p != null && p.ChestId == knownChestId && p.SessionId != session.SessionId);
            }

            InventoryPendingObservation? pending = null;
            foreach (InventoryPendingObservation item in _data.PendingObservations)
            {
                if (item != null && item.SessionId == session.SessionId)
                {
                    pending = item;
                    break;
                }
            }

            if (pending == null)
            {
                pending = new InventoryPendingObservation { SessionId = session.SessionId };
                _data.PendingObservations.Add(pending);
            }

            pending.ObservationId = session.Observation.ObservationId;
            pending.ObservedAt = session.LastScanAt != default ? session.LastScanAt : session.StartedAt;
            pending.Reason = reason;
            pending.ChestId = session.Outcome == ChestMatchOutcome.Uncertain ? 0 : session.ChestId;
            pending.CandidateChestIds = session.Outcome == ChestMatchOutcome.Uncertain
                ? session.Candidates.ToList()
                : (session.ChestId > 0 ? new List<int> { session.ChestId } : new List<int>());
            pending.Target = session.Observation.Clone();
            pending.RowsComplete = IsCompleteSnapshot(session.Rows);
            pending.Rows = ToRowModels(TrimEmptyEdgeRows(DeepCopyRows(session.Rows)));

            // 上限保护：只保留最近的若干条待确认观察，避免长期积累导致账本无限增长
            if (_data.PendingObservations.Count > MaxPendingObservations)
            {
                _data.PendingObservations = _data.PendingObservations
                    .Where(p => p != null)
                    .OrderByDescending(p => p.ObservedAt)
                    .Take(MaxPendingObservations)
                    .OrderBy(p => p.ObservedAt)
                    .ToList();
            }
        }

        private string FormatChestLog(ActiveChestSession session, bool updated, string reason)
        {
            int candidateCount = session.Outcome == ChestMatchOutcome.Uncertain ? session.Candidates.Count : 0;
            string candidates = candidateCount > 0 ? string.Join(",", session.Candidates.Select(c => $"Chest_{c:000}")) : "-";
            string chestIdText = session.ChestId > 0 ? $"Chest_{session.ChestId:000}" : "-";
            return $"[ChestRecognition] Session=Session_{session.SessionId:000} Match={OutcomeText(session.Outcome)} " +
                   $"ChestId={chestIdText} Evidence={(session.MatchEvidence.Length > 0 ? session.MatchEvidence : "-")} " +
                   $"Confidence={session.MatchConfidence:0.00} Candidates={candidates} " +
                   $"InventoryUpdated={(updated ? "true" : "false")} Reason={(reason.Length > 0 ? reason : "-")}";
        }

        private static string OutcomeText(ChestMatchOutcome outcome) => outcome switch
        {
            ChestMatchOutcome.Matched => "Matched",
            ChestMatchOutcome.NewChest => "NewChest",
            _ => "Uncertain",
        };

        // ===== 行序列（token）工具 =====

        /// <summary>把网格扫描结果转成按行排列的 token（行优先，宽度补齐）。</summary>
        private static List<List<string>> BuildRowTokens(InventoryGridScan grid)
        {
            int width = 0;
            foreach (InventoryCellResult cell in grid.Cells)
            {
                if (cell.Col + 1 > width) width = cell.Col + 1;
            }
            if (width == 0) return new List<List<string>>();

            var rowMap = new SortedDictionary<int, List<string>>();
            foreach (InventoryCellResult cell in grid.Cells)
            {
                if (cell.Col < 0 || cell.Row < 0) continue;
                if (!rowMap.TryGetValue(cell.Row, out List<string>? tokens))
                {
                    tokens = new List<string>(width);
                    for (int i = 0; i < width; i++) tokens.Add(TokenEmpty);
                    rowMap[cell.Row] = tokens;
                }
                while (tokens.Count <= cell.Col) tokens.Add(TokenEmpty);
                tokens[cell.Col] = TokenFor(cell);
            }

            var rows = new List<List<string>>(rowMap.Count);
            foreach (List<string> tokens in rowMap.Values)
            {
                while (tokens.Count < width) tokens.Add(TokenEmpty);
                rows.Add(tokens);
            }
            return rows;
        }

        private static string TokenFor(InventoryCellResult cell)
        {
            switch (cell.Status)
            {
                case InventoryCellStatus.Empty:
                    return TokenEmpty;
                case InventoryCellStatus.Covered:
                    return TokenCovered;
                case InventoryCellStatus.Ok:
                case InventoryCellStatus.Alias:
                    if (cell.Quantity.HasValue && !string.IsNullOrEmpty(cell.CanonicalName))
                        return ItemPrefix + cell.CanonicalName + "|" + cell.Quantity.Value;
                    return TokenUnknown;
                default:
                    return TokenUnknown;
            }
        }

        private static bool IsDirtyToken(string token) => token == TokenUnknown || token == TokenCovered;

        private static bool IsItemToken(string token) => !string.IsNullOrEmpty(token)
            && token.Length > ItemPrefix.Length
            && token.StartsWith(ItemPrefix, StringComparison.Ordinal);

        private static bool TryParseItemToken(string token, out string name, out int quantity)
        {
            name = "";
            quantity = 0;
            if (!IsItemToken(token)) return false;

            int sep = token.LastIndexOf('|');
            if (sep <= ItemPrefix.Length) return false;
            name = token.Substring(ItemPrefix.Length, sep - ItemPrefix.Length);
            if (name.Length == 0) return false;
            return int.TryParse(token.Substring(sep + 1), out quantity) && quantity > 0;
        }

        private static bool RowHasItem(List<string> row)
        {
            foreach (string token in row)
            {
                if (IsItemToken(token)) return true;
            }
            return false;
        }

        /// <summary>
        /// 会话行合并（滚动去重）：
        ///   1) 在所有偏移里找「无冲突且至少一行确定匹配（含物品 token）」的最佳对齐位置；
        ///   2) 命中则把新行拼接在已有序列对应位置（滚回原处 / 重复扫同一屏不新增行，重叠行只计一次）；
        ///   3) 找不到对齐（向下滚过整屏）则追加到序列末尾；
        ///   4) 重叠行逐列合并：确定值优先于遮挡 / 未识别（通配）token。
        /// </summary>
        private static void MergeRows(List<List<string>> existing, List<List<string>> incoming)
        {
            int width = 0;
            foreach (List<string> row in existing) if (row.Count > width) width = row.Count;
            foreach (List<string> row in incoming) if (row.Count > width) width = row.Count;
            if (width == 0) return;

            PadRows(existing, width);
            PadRows(incoming, width);

            if (existing.Count == 0)
            {
                foreach (List<string> row in incoming) existing.Add(new List<string>(row));
                return;
            }

            int bestOffset = int.MinValue;
            int bestStrong = 0;
            int bestOverlap = 0;
            int bestAbs = int.MaxValue;

            for (int offset = -(incoming.Count - 1); offset <= existing.Count - 1; offset++)
            {
                int strong = 0;
                int overlap = 0;
                bool conflict = false;

                for (int j = 0; j < incoming.Count; j++)
                {
                    int i = offset + j;
                    if (i < 0 || i >= existing.Count) continue;
                    overlap++;

                    RowRelation rel = CompareRow(existing[i], incoming[j]);
                    if (rel == RowRelation.Conflict)
                    {
                        conflict = true;
                        break;
                    }
                    if (rel == RowRelation.StrongMatch) strong++;
                }

                if (conflict || strong == 0) continue;

                int abs = Math.Abs(offset);
                bool better = strong > bestStrong
                    || (strong == bestStrong && overlap > bestOverlap)
                    || (strong == bestStrong && overlap == bestOverlap && abs < bestAbs);
                if (better)
                {
                    bestOffset = offset;
                    bestStrong = strong;
                    bestOverlap = overlap;
                    bestAbs = abs;
                }
            }

            if (bestOffset == int.MinValue)
            {
                foreach (List<string> row in incoming) existing.Add(new List<string>(row));
                return;
            }

            int start = Math.Min(0, bestOffset);
            int end = Math.Max(existing.Count, bestOffset + incoming.Count);
            var merged = new List<List<string>>(end - start);
            for (int idx = start; idx < end; idx++)
            {
                int ai = idx;
                int bj = idx - bestOffset;
                bool hasA = ai >= 0 && ai < existing.Count;
                bool hasB = bj >= 0 && bj < incoming.Count;
                if (hasA && hasB) merged.Add(MergeRow(existing[ai], incoming[bj]));
                else if (hasA) merged.Add(new List<string>(existing[ai]));
                else merged.Add(new List<string>(incoming[bj]));
            }

            existing.Clear();
            existing.AddRange(merged);
        }

        private enum RowRelation
        {
            Conflict,
            Match,
            StrongMatch,
        }

        private static RowRelation CompareRow(List<string> a, List<string> b)
        {
            bool strong = false;
            int n = Math.Min(a.Count, b.Count);
            for (int c = 0; c < n; c++)
            {
                string ta = a[c];
                string tb = b[c];
                if (ta == tb)
                {
                    if (IsItemToken(ta)) strong = true;
                    continue;
                }
                if (IsDirtyToken(ta) || IsDirtyToken(tb)) continue;
                return RowRelation.Conflict;
            }
            return strong ? RowRelation.StrongMatch : RowRelation.Match;
        }

        private static List<string> MergeRow(List<string> a, List<string> b)
        {
            int n = Math.Max(a.Count, b.Count);
            var merged = new List<string>(n);
            for (int c = 0; c < n; c++)
            {
                string ta = c < a.Count ? a[c] : TokenEmpty;
                string tb = c < b.Count ? b[c] : TokenEmpty;
                if (ta == tb)
                {
                    merged.Add(ta);
                }
                else if (IsDirtyToken(ta) && !IsDirtyToken(tb))
                {
                    merged.Add(tb);
                }
                else if (IsDirtyToken(tb) && !IsDirtyToken(ta))
                {
                    merged.Add(ta);
                }
                else if (IsDirtyToken(ta) && IsDirtyToken(tb))
                {
                    merged.Add(ta == TokenUnknown || tb == TokenUnknown ? TokenUnknown : ta);
                }
                else
                {
                    merged.Add(ta);
                }
            }
            return merged;
        }

        private static void PadRows(List<List<string>> rows, int width)
        {
            foreach (List<string> row in rows)
            {
                while (row.Count < width) row.Add(TokenEmpty);
            }
        }

        /// <summary>
        /// 会话行序列是否构成「完整快照」：
        ///   · 有物品时：末行不含任何物品 token（看到箱底空白）→ 完整；末行仍有物品 → 下方可能有更多行，不完整；
        ///   · 没有物品时：至少存在一行干净空格（全 E）才认为是真正的空箱，否则视为无效观察（不覆盖库存）。
        /// </summary>
        public static bool IsCompleteSnapshotTokens(IReadOnlyList<List<string>> rows)
        {
            if (rows == null || rows.Count == 0) return false;
            bool hasItem = false;
            bool hasCleanEmptyRow = false;
            bool lastRowHasItem = false;

            foreach (List<string> row in rows)
            {
                if (row == null) continue;
                bool rowHasItem = false;
                bool rowAllEmpty = row.Count > 0;
                foreach (string token in row)
                {
                    if (IsItemToken(token))
                    {
                        rowHasItem = true;
                        rowAllEmpty = false;
                    }
                    else if (token != TokenEmpty)
                    {
                        rowAllEmpty = false;
                    }
                }
                if (rowHasItem) hasItem = true;
                if (rowAllEmpty) hasCleanEmptyRow = true;
                lastRowHasItem = rowHasItem;
            }

            return hasItem ? !lastRowHasItem : hasCleanEmptyRow;
        }

        private static bool IsCompleteSnapshot(List<List<string>> rows) => IsCompleteSnapshotTokens(rows);

        /// <summary>提交快照时：本次遮挡 / 未识别的格子继承同位置旧快照的确定值；干净值（含空格 E）以本次为准。</summary>
        private static List<List<string>> InheritDirtyTokens(List<List<string>> incoming, List<List<string>> previous)
        {
            var result = new List<List<string>>(incoming.Count);
            for (int r = 0; r < incoming.Count; r++)
            {
                List<string> row = incoming[r];
                var merged = new List<string>(row.Count);
                for (int c = 0; c < row.Count; c++)
                {
                    string token = row[c];
                    if (IsDirtyToken(token) && r < previous.Count && c < previous[r].Count)
                    {
                        string prev = previous[r][c];
                        if (IsItemToken(prev) || prev == TokenEmpty) token = prev;
                    }
                    merged.Add(token);
                }
                result.Add(merged);
            }
            return result;
        }

        private static List<List<string>> DeepCopyRows(List<List<string>> rows)
        {
            var copy = new List<List<string>>(rows.Count);
            foreach (List<string> row in rows) copy.Add(new List<string>(row));
            return copy;
        }

        private static List<List<string>> TrimEmptyEdgeRows(List<List<string>> rows)
        {
            int start = 0;
            int end = rows.Count - 1;
            while (start <= end && !RowHasItem(rows[start])) start++;
            while (end >= start && !RowHasItem(rows[end])) end--;
            if (start == 0 && end == rows.Count - 1) return rows;

            var trimmed = new List<List<string>>(Math.Max(0, end - start + 1));
            for (int i = start; i <= end; i++) trimmed.Add(rows[i]);
            return trimmed;
        }

        private static List<List<string>> RowsToTokenLists(List<InventoryChestRow> rows)
        {
            var list = new List<List<string>>(rows.Count);
            foreach (InventoryChestRow row in rows)
                list.Add(row?.Tokens != null ? new List<string>(row.Tokens) : new List<string>());
            return list;
        }

        private static List<InventoryChestRow> ToRowModels(List<List<string>> rows)
        {
            var list = new List<InventoryChestRow>(rows.Count);
            foreach (List<string> row in rows)
                list.Add(new InventoryChestRow { Tokens = new List<string>(row) });
            return list;
        }

        // ===== 清单日志：仓库物品增加 / 减少记录 =====

        /// <summary>当前已确认库存的物品总数表（背包 + 已确认箱子快照）。</summary>
        private Dictionary<string, int> ComputeConfirmedTotalsLocked()
        {
            var totals = new Dictionary<string, int>(StringComparer.Ordinal);

            void Add(string name, int quantity)
            {
                if (quantity <= 0 || string.IsNullOrEmpty(name)) return;
                totals[name] = totals.TryGetValue(name, out int current) ? current + quantity : quantity;
            }

            if (_data.Bag?.Stacks != null)
            {
                foreach (InventoryStackEntry entry in _data.Bag.Stacks)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Name) || entry.Quantity <= 0) continue;
                    Add(entry.Name, entry.Quantity);
                }
            }

            foreach (InventoryChestRecord chest in _data.Chests)
            {
                if (chest == null || !chest.HasConfirmedSnapshot) continue;
                foreach (InventoryChestRow row in chest.Rows)
                {
                    if (row?.Tokens == null) continue;
                    foreach (string token in row.Tokens)
                    {
                        if (TryParseItemToken(token, out string name, out int quantity)) Add(name, quantity);
                    }
                }
            }

            return totals;
        }

        /// <summary>
        /// 对比变更前后的已确认库存总数，为每个增加 / 减少的物品写入清单日志（带日期），并记录物品最近变动时间。
        /// </summary>
        private List<string> RecordInventoryDeltaLocked(Dictionary<string, int> before, DateTime when, string source)
        {
            Dictionary<string, int> after = ComputeConfirmedTotalsLocked();
            var lines = new List<string>();

            var names = new HashSet<string>(before.Keys, StringComparer.Ordinal);
            foreach (string key in after.Keys) names.Add(key);

            bool any = false;
            foreach (string name in names)
            {
                before.TryGetValue(name, out int oldQty);
                after.TryGetValue(name, out int newQty);
                if (oldQty == newQty) continue;

                any = true;
                int delta = newQty - oldQty;
                _data.Journal.Add(new InventoryJournalEntry
                {
                    Timestamp = when,
                    CanonicalName = name,
                    Delta = delta,
                    TotalAfter = newQty,
                    Source = source,
                });
                _data.ItemUpdatedAt[name] = when;
                lines.Add($"[物品变化] {_catalog.DisplayName(name)} {(delta > 0 ? "+" : "")}{delta}（{source}，当前 {newQty}）");
            }

            if (any && _data.Journal.Count > MaxJournalEntries)
                _data.Journal.RemoveRange(0, _data.Journal.Count - MaxJournalEntries);
            return lines;
        }

        // ===== 汇总（只统计已确认库存；待确认观察单独列出） =====

        private InventoryLedgerSummary BuildSummaryLocked()
        {
            var builders = new Dictionary<string, RowBuilder>(StringComparer.Ordinal);
            var sources = new List<InventorySourceSummary>();
            var chestSummaries = new List<InventoryChestSummary>();
            var pendingSummaries = new List<InventoryPendingSummary>();
            int grandTotal = 0;

            // 背包：一份当前快照
            if (_data.Bag != null)
            {
                InventorySourceSnapshot bag = _data.Bag;
                int bagTotal = 0;
                int bagStacks = 0;
                foreach (InventoryStackEntry entry in bag.Stacks)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Name) || entry.Quantity <= 0) continue;
                    bagTotal += entry.Quantity;
                    bagStacks++;
                    AddToBuilder(builders, entry.Name, entry.Quantity, BagSource);
                }

                grandTotal += bagTotal;
                sources.Add(new InventorySourceSummary
                {
                    Key = BagSource,
                    Label = string.IsNullOrWhiteSpace(bag.Label) ? BagSource : bag.Label,
                    ScannedAt = bag.ScannedAt,
                    TotalQuantity = bagTotal,
                    StackCount = bagStacks,
                });
            }

            // 储物箱：每个 ChestId 的已确认快照累加；未确认的箱子不计入已确认库存
            int chestTotal = 0;
            int chestStacks = 0;
            DateTime latest = DateTime.MinValue;
            string chestLabel = "";

            foreach (InventoryChestRecord chest in _data.Chests.Where(c => c != null).OrderBy(c => c.Id))
            {
                if (!chest.HasConfirmedSnapshot) continue;

                int boxTotal = 0;
                int boxStacks = 0;
                foreach (InventoryChestRow row in chest.Rows)
                {
                    if (row?.Tokens == null) continue;
                    foreach (string token in row.Tokens)
                    {
                        if (!TryParseItemToken(token, out string name, out int quantity)) continue;
                        boxTotal += quantity;
                        boxStacks++;
                        AddToBuilder(builders, name, quantity, ChestSource);
                    }
                }

                if (boxStacks == 0 && chest.Rows.Count == 0) continue;

                chestTotal += boxTotal;
                chestStacks += boxStacks;
                if (chest.UpdatedAt > latest) latest = chest.UpdatedAt;
                if (!string.IsNullOrWhiteSpace(chest.Label)) chestLabel = chest.Label;

                chestSummaries.Add(new InventoryChestSummary
                {
                    Id = chest.Id,
                    TotalQuantity = boxTotal,
                    StackCount = boxStacks,
                    UpdatedAt = chest.UpdatedAt,
                    IdentityState = string.IsNullOrEmpty(chest.IdentityState) ? "legacy" : chest.IdentityState,
                });
            }

            if (chestSummaries.Count > 0)
            {
                grandTotal += chestTotal;
                sources.Add(new InventorySourceSummary
                {
                    Key = ChestSource,
                    Label = string.IsNullOrWhiteSpace(chestLabel) ? "储物箱" : chestLabel,
                    ScannedAt = latest,
                    TotalQuantity = chestTotal,
                    StackCount = chestStacks,
                    BatchCount = chestSummaries.Count,
                });
            }

            // 待确认观察（不进入已确认库存总量）
            int pendingTotal = 0;
            foreach (InventoryPendingObservation pending in _data.PendingObservations.Where(p => p != null).OrderBy(p => p.ObservedAt))
            {
                int pendingQty = 0;
                int pendingStacks = 0;
                foreach (InventoryChestRow row in pending.Rows)
                {
                    if (row?.Tokens == null) continue;
                    foreach (string token in row.Tokens)
                    {
                        if (!TryParseItemToken(token, out _, out int quantity)) continue;
                        pendingQty += quantity;
                        pendingStacks++;
                    }
                }
                pendingTotal += pendingQty;
                pendingSummaries.Add(new InventoryPendingSummary
                {
                    ObservationId = pending.ObservationId,
                    SessionId = pending.SessionId,
                    ChestId = pending.ChestId,
                    Reason = pending.Reason,
                    ObservedAt = pending.ObservedAt,
                    TotalQuantity = pendingQty,
                    StackCount = pendingStacks,
                    RowsComplete = pending.RowsComplete,
                    CandidateChestIds = pending.CandidateChestIds ?? new List<int>(),
                });
            }

            var rows = new List<InventoryLedgerRow>(builders.Count);
            foreach (RowBuilder b in builders.Values)
            {
                if (b.Total <= 0) continue;

                var sourceParts = new List<string>(3);
                if (b.BagQty > 0) sourceParts.Add($"背包 {b.BagQty}");
                if (b.ChestQty > 0) sourceParts.Add($"储物箱 {b.ChestQty}");
                if (b.OtherQty > 0) sourceParts.Add($"其它 {b.OtherQty}");

                double share = grandTotal > 0 ? b.Total * 100.0 / grandTotal : 0;
                rows.Add(new InventoryLedgerRow
                {
                    CanonicalName = b.Name,
                    DisplayName = _catalog.DisplayName(b.Name),
                    TextureLabel = InventoryCatalog.TextureLabel(b.Name),
                    Category = InventoryCatalog.Category(b.Name),
                    Total = b.Total,
                    GroupNote = InventoryCatalog.GroupNote(b.Total),
                    BagQty = b.BagQty,
                    ChestQty = b.ChestQty,
                    StackCount = b.Stacks,
                    SourceText = string.Join(" · ", sourceParts),
                    StacksText = $"{b.Stacks} 格",
                    ShareText = $"{share:0.0}%",
                    LastUpdatedAt = _data.ItemUpdatedAt.TryGetValue(b.Name, out DateTime lastUpdated)
                        ? lastUpdated
                        : DateTime.MinValue,
                });
            }

            rows.Sort((a, c) =>
            {
                int cmp = c.Total.CompareTo(a.Total);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.CanonicalName, c.CanonicalName);
            });

            // 清单日志（最新在上，最多展示最近 200 条）
            var journal = new List<InventoryJournalSummary>();
            for (int i = _data.Journal.Count - 1; i >= 0 && journal.Count < 200; i--)
            {
                InventoryJournalEntry entry = _data.Journal[i];
                if (entry == null) continue;
                journal.Add(new InventoryJournalSummary
                {
                    Timestamp = entry.Timestamp,
                    CanonicalName = entry.CanonicalName,
                    DisplayName = _catalog.DisplayName(entry.CanonicalName),
                    Delta = entry.Delta,
                    TotalAfter = entry.TotalAfter,
                    Source = entry.Source,
                });
            }

            return new InventoryLedgerSummary
            {
                Rows = rows,
                Sources = sources,
                Chests = chestSummaries,
                Pending = pendingSummaries,
                Journal = journal,
                PendingTotalQuantity = pendingTotal,
                TotalQuantity = grandTotal,
                TotalKinds = rows.Count,
            };
        }

        private static void AddToBuilder(Dictionary<string, RowBuilder> builders, string name, int quantity, string sourceKey)
        {
            if (!builders.TryGetValue(name, out RowBuilder? builder))
            {
                builder = new RowBuilder(name);
                builders[name] = builder;
            }

            builder.Total += quantity;
            builder.Stacks++;
            if (sourceKey == BagSource) builder.BagQty += quantity;
            else if (sourceKey == ChestSource) builder.ChestQty += quantity;
            else builder.OtherQty += quantity;
        }

        // ===== 持久化与旧版本迁移 =====

        /// <summary>保存账本（调用方必须持有 _sync）；失败时返回告警文本，由调用方在锁外记录日志。</summary>
        private string? SaveLocked()
        {
            _data.SchemaVersion = CurrentSchemaVersion;
            if (!JsonFile.Save(_path, _data, out _, out string? error))
                return $"保存物品账本失败（{_path}）：{error}";
            return null;
        }

        /// <summary>持锁路径禁止直接写日志（LogService 会同步 Invoke 到 UI 线程），统一在锁外调用。</summary>
        private void LogIfError(string? message)
        {
            if (message != null) _log.Warning("物品识别", message);
        }

        private void Load()
        {
            InventoryLedgerData? data = JsonFile.Load<InventoryLedgerData>(_path, out _, out string? error);
            if (error != null)
            {
                string? backup = JsonFile.Quarantine(_path);
                _log.Warning("物品识别",
                    backup == null
                        ? $"读取物品账本失败，已使用空清单：{error}"
                        : $"读取物品账本失败，已使用空清单（损坏文件备份为 {backup}）：{error}");
                return;
            }

            if (data == null) return;

            int loadedVersion = data.SchemaVersion;

            data.Chests ??= new List<InventoryChestRecord>();
            data.Chests.RemoveAll(c => c == null);
            foreach (InventoryChestRecord chest in data.Chests)
            {
                chest.Rows ??= new List<InventoryChestRow>();
                chest.Rows.RemoveAll(r => r == null);
                foreach (InventoryChestRow row in chest.Rows)
                    row.Tokens ??= new List<string>();
                if (string.IsNullOrEmpty(chest.IdentityState)) chest.IdentityState = "legacy";
            }

            data.PendingObservations ??= new List<InventoryPendingObservation>();
            data.PendingObservations.RemoveAll(p => p == null);
            foreach (InventoryPendingObservation pending in data.PendingObservations)
            {
                pending.CandidateChestIds ??= new List<int>();
                pending.Rows ??= new List<InventoryChestRow>();
                pending.Rows.RemoveAll(r => r == null);
                foreach (InventoryChestRow row in pending.Rows)
                    row.Tokens ??= new List<string>();
            }

            // v5 新增字段：旧文件没有日志 / 最近变动时间，补空集合（历史记录不伪造时间）
            data.Journal ??= new List<InventoryJournalEntry>();
            data.Journal.RemoveAll(e => e == null);
            data.ItemUpdatedAt ??= new Dictionary<string, DateTime>(StringComparer.Ordinal);

            if (data.Bag != null)
            {
                data.Bag.Stacks ??= new List<InventoryStackEntry>();
                data.Bag.Stacks.RemoveAll(s => s == null);
            }

            // 旧格式 v1（按来源覆盖的快照）→ 背包 + 储物箱批次
            if (data.Sources != null && data.Bag == null && data.Chests.Count == 0)
            {
                foreach (KeyValuePair<string, InventorySourceSnapshot> pair in data.Sources)
                {
                    InventorySourceSnapshot? snap = pair.Value;
                    if (snap == null) continue;
                    snap.Stacks ??= new List<InventoryStackEntry>();
                    snap.Stacks.RemoveAll(s => s == null);

                    if (string.Equals(pair.Key, BagSource, StringComparison.OrdinalIgnoreCase))
                    {
                        data.Bag = snap;
                    }
                    else if (string.Equals(pair.Key, ChestSource, StringComparison.OrdinalIgnoreCase) && snap.Stacks.Count > 0)
                    {
                        data.ChestBatches ??= new List<InventorySourceSnapshot>();
                        data.ChestBatches.Add(snap);
                    }
                }
            }
            data.Sources = null;

            // 旧格式 v2（无箱号的储物箱批次）→ 每批转为独立旧记录（legacy，待关联）
            if (data.ChestBatches != null)
            {
                int nextId = data.NextChestId < 1 ? 1 : data.NextChestId;
                foreach (InventoryChestRecord chest in data.Chests)
                    if (chest.Id >= nextId) nextId = chest.Id + 1;

                foreach (InventorySourceSnapshot batch in data.ChestBatches)
                {
                    if (batch?.Stacks == null || batch.Stacks.Count == 0) continue;

                    var record = new InventoryChestRecord
                    {
                        Id = nextId++,
                        Label = string.IsNullOrWhiteSpace(batch.Label) ? "储物箱" : batch.Label,
                        FirstSeenAt = batch.ScannedAt,
                        UpdatedAt = batch.ScannedAt,
                        IdentityState = "legacy",
                        HasConfirmedSnapshot = true,
                        Rows = RowsFromStacks(batch.Stacks),
                    };
                    data.Chests.Add(record);
                }
                data.ChestBatches = null;
            }

            // 箱号 / 会话号计数器至少大于已用编号
            int minimumNextChest = data.NextChestId < 1 ? 1 : data.NextChestId;
            foreach (InventoryChestRecord chest in data.Chests)
                if (chest.Id >= minimumNextChest) minimumNextChest = chest.Id + 1;
            data.NextChestId = minimumNextChest;
            if (data.NextSessionId < 1) data.NextSessionId = 1;

            _data = data;

            // 旧版本数据：保留原文件副本后再按新格式落盘（转换可追踪）
            if (loadedVersion < CurrentSchemaVersion)
            {
                string? backup = null;
                try
                {
                    if (File.Exists(_path))
                    {
                        backup = _path + $".pre_v{CurrentSchemaVersion}.bak";
                        if (!File.Exists(backup)) File.Copy(_path, backup);
                        else backup = null;
                    }
                }
                catch (Exception ex)
                {
                    _log.Warning("物品识别", $"备份旧版账本失败（继续迁移）：{ex.Message}");
                }

                int legacyCount = _data.Chests.Count(c => c != null && string.Equals(c.IdentityState, "legacy", StringComparison.OrdinalIgnoreCase));
                _log.Info("物品识别",
                    $"物品账本已从旧版本（v{loadedVersion}）迁移到 v{CurrentSchemaVersion}：旧箱子记录 {legacyCount} 个标记为待关联（legacy），不参与自动合并" +
                    (backup != null ? $"；原文件备份为 {Path.GetFileName(backup)}" : ""));
                string? saveError = SaveLocked();
                if (saveError != null) _log.Warning("物品识别", saveError);
            }
        }

        private static List<InventoryChestRow> RowsFromStacks(List<InventoryStackEntry> stacks)
        {
            var rowMap = new SortedDictionary<int, List<string>>();

            foreach (InventoryStackEntry entry in stacks)
            {
                if (!rowMap.TryGetValue(entry.Row, out List<string>? tokens))
                {
                    tokens = new List<string>(4);
                    rowMap[entry.Row] = tokens;
                }
                while (tokens.Count <= entry.Col) tokens.Add(TokenEmpty);
                tokens[entry.Col] = ItemPrefix + entry.Name + "|" + entry.Quantity;
            }

            int width = 0;
            foreach (List<string> tokens in rowMap.Values)
                if (tokens.Count > width) width = tokens.Count;
            if (width == 0) return new List<InventoryChestRow>();
            PadRows(rowMap.Values.ToList(), width);

            return ToRowModels(rowMap.Values.ToList());
        }

        private sealed class RowBuilder
        {
            public RowBuilder(string name) => Name = name;

            public string Name { get; }
            public int Total;
            public int BagQty;
            public int ChestQty;
            public int OtherQty;
            public int Stacks;
        }
    }
}
