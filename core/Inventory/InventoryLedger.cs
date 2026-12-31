using NG_bear.core.Logging;
using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace NG_bear.core.Inventory
{
    /// <summary>储物箱里一行（4 列）的格 token：E 空 / ? 未识别 / C 遮挡 / I|规范贴图名|数量 已识别堆叠。</summary>
    public sealed class InventoryChestRow
    {
        public List<string> Tokens { get; set; } = new();
    }

    /// <summary>一个箱号（一次打开箱子期间的所有滚动识别合并到同一条记录）。</summary>
    public sealed class InventoryChestRecord
    {
        public int Id { get; set; }
        public string Label { get; set; } = "储物箱";
        public DateTime FirstSeenAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        /// <summary>按行保存的箱子内容（行序列）；滚动识别时按行对齐合并，重叠行不重复计数。</summary>
        public List<InventoryChestRow> Rows { get; set; } = new();
    }

    /// <summary>
    /// 账本文件结构：
    ///   - 背包（Bag）：最近一次扫描的快照（覆盖，代表背包当前内容）；
    ///   - 储物箱（Chests）：按箱号保存，一次打开只分配一个箱号，滚动时同一箱号内按行对齐合并去重；
    ///   - NextChestId：下一个可用箱号。
    /// </summary>
    public sealed class InventoryLedgerData
    {
        public InventorySourceSnapshot? Bag { get; set; }
        public List<InventoryChestRecord> Chests { get; set; } = new();
        public int NextChestId { get; set; } = 1;

        /// <summary>旧格式（v2：无箱号的储物箱批次）仅用于读入迁移，保存时不再写出。</summary>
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
        /// <summary>累加批次数量（储物箱 = 已识别的箱子数；背包固定为 0）。</summary>
        public int BatchCount { get; init; }
    }

    /// <summary>单个储物箱（某个箱号）的汇总。</summary>
    public sealed class InventoryChestSummary
    {
        public int Id { get; init; }
        public int TotalQuantity { get; init; }
        public int StackCount { get; init; }
        public DateTime UpdatedAt { get; init; }
    }

    /// <summary>物品清单的完整汇总结果。</summary>
    public sealed class InventoryLedgerSummary
    {
        public IReadOnlyList<InventoryLedgerRow> Rows { get; init; } = Array.Empty<InventoryLedgerRow>();
        public IReadOnlyList<InventorySourceSummary> Sources { get; init; } = Array.Empty<InventorySourceSummary>();
        public IReadOnlyList<InventoryChestSummary> Chests { get; init; } = Array.Empty<InventoryChestSummary>();
        public int TotalQuantity { get; init; }
        public int TotalKinds { get; init; }
    }

    /// <summary>
    /// 物品账本（仓库系统的初版）：识别结果写入后，
    ///   - 背包：覆盖为本次背包快照（同一背包重复识别不会重复累加）；
    ///   - 储物箱：按「箱号」记录。箱号由识别服务在每次打开箱子时分配（不依赖内容，几个内容相同的箱子也有各自编号）；
    ///     同一箱滚动多次识别都写入同一箱号，按行序列对齐合并，重叠行只计一次；
    /// 清单按物品汇总总数、99/组备注、来源拆分与占比，并持久化到 %AppData%\NG_bear\data\inventory_ledger.json。
    /// </summary>
    public sealed class InventoryLedger
    {
        public const string BagSource = "bag";
        public const string ChestSource = "chest";

        private const string TokenEmpty = "E";
        private const string TokenUnknown = "?";
        private const string TokenCovered = "C";
        private const string ItemPrefix = "I|";

        private readonly string _path;
        private readonly ILogService _log;
        private readonly InventoryCatalog _catalog;
        private readonly object _sync = new();
        private InventoryLedgerData _data = new();

        public InventoryLedger(string path, InventoryCatalog catalog, ILogService log)
        {
            _path = path;
            _catalog = catalog;
            _log = log;
            Load();
        }

        /// <summary>账本内容变化（可能在后台线程触发，界面自行切回 UI 线程）。</summary>
        public event Action? Changed;

        /// <summary>分配一个新的储物箱编号（每次打开箱子调用一次），立即持久化保证编号跨重启不重复。</summary>
        public int AllocateChestId()
        {
            int id;
            lock (_sync)
            {
                id = AllocateChestIdLocked();
                SaveLocked();
            }
            return id;
        }

        /// <summary>
        /// 写入一次识别的结果：
        ///   - 背包网格覆盖为当前快照；
        ///   - 储物箱网格写入指定箱号（chestId &lt;= 0 时自动分配新箱号），按行对齐合并到该箱已有内容里，滚动重叠不重复计数。
        /// </summary>
        public void Apply(InventoryScanResult result, int chestId = 0)
        {
            if (result == null) return;

            lock (_sync)
            {
                foreach (InventoryGridScan grid in result.Grids)
                {
                    if (string.IsNullOrEmpty(grid.SourceKey)) continue;

                    if (string.Equals(grid.SourceKey, ChestSource, StringComparison.OrdinalIgnoreCase))
                    {
                        ApplyChestGridLocked(grid, chestId, result.ScannedAt);
                        continue;
                    }

                    var snapshot = new InventorySourceSnapshot
                    {
                        Label = grid.SourceLabel,
                        ScannedAt = result.ScannedAt,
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

                    _data.Bag = snapshot;
                }

                SaveLocked();
            }

            Changed?.Invoke();
        }

        /// <summary>清空全部来源（箱号计数也重新从 #1 开始）。</summary>
        public void Clear()
        {
            lock (_sync)
            {
                _data = new InventoryLedgerData();
                SaveLocked();
            }

            Changed?.Invoke();
        }

        /// <summary>把当前账本汇总成可直接展示的清单（总数、99/组、来源拆分、占比）。</summary>
        public InventoryLedgerSummary Summarize()
        {
            lock (_sync)
            {
                return BuildSummaryLocked();
            }
        }

        private int AllocateChestIdLocked()
        {
            if (_data.NextChestId < 1) _data.NextChestId = 1;
            int id = _data.NextChestId;
            _data.NextChestId = id + 1;
            return id;
        }

        // ===== 储物箱：行序列合并 =====

        private void ApplyChestGridLocked(InventoryGridScan grid, int chestId, DateTime scannedAt)
        {
            List<List<string>> rows = BuildRowTokens(grid);
            if (rows.Count == 0) return;

            if (chestId <= 0) chestId = AllocateChestIdLocked();

            bool hasItem = false;
            foreach (List<string> row in rows)
            {
                foreach (string token in row)
                {
                    if (!IsItemToken(token)) continue;
                    hasItem = true;
                    break;
                }
                if (hasItem) break;
            }

            InventoryChestRecord? record = null;
            foreach (InventoryChestRecord chest in _data.Chests)
            {
                if (chest != null && chest.Id == chestId)
                {
                    record = chest;
                    break;
                }
            }

            if (record == null)
            {
                // 空箱 / 整屏被遮挡且没有识别到物品时不建立记录
                if (!hasItem) return;
                record = new InventoryChestRecord
                {
                    Id = chestId,
                    Label = string.IsNullOrWhiteSpace(grid.SourceLabel) ? "储物箱" : grid.SourceLabel,
                    FirstSeenAt = scannedAt,
                };
                _data.Chests.Add(record);
            }
            else if (!hasItem)
            {
                // 已有内容的箱子扫到一帧全空 / 全遮挡（如 tooltip 盖住整屏），不覆盖已有记录
                return;
            }

            MergeChestRows(record, rows);
            TrimEmptyEdgeRows(record.Rows);
            record.UpdatedAt = scannedAt;
            _log.Info("物品识别", $"储物箱 #{chestId} 已合并本次识别：共 {record.Rows.Count} 行");
        }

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
                if (cell.Col >= tokens.Count)
                {
                    while (tokens.Count <= cell.Col) tokens.Add(TokenEmpty);
                }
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

        /// <summary>
        /// 把本次扫描的行合并进箱子已有的行序列：
        ///   1) 在所有偏移里找「无冲突且至少有一行确定匹配（含物品 token）」的最佳对齐位置（重叠的行 = 滚动后仍可见的同一批行）；
        ///   2) 命中时把新行拼接在已有序列对应位置（滚回原处 / 重复扫同一屏不会新增行）；
        ///   3) 找不到对齐（向下滚过一整屏，新行与旧行无重叠）则追加到序列末尾；
        ///   4) 重叠行逐列合并：确定值优先于遮挡 / 未识别（通配）token。
        /// </summary>
        private static void MergeChestRows(InventoryChestRecord record, List<List<string>> incoming)
        {
            var existing = new List<List<string>>(record.Rows.Count);
            foreach (InventoryChestRow row in record.Rows)
                existing.Add(row?.Tokens != null ? new List<string>(row.Tokens) : new List<string>());

            int width = 0;
            foreach (List<string> row in existing) if (row.Count > width) width = row.Count;
            foreach (List<string> row in incoming) if (row.Count > width) width = row.Count;
            if (width == 0) return;

            PadRows(existing, width);
            PadRows(incoming, width);

            if (existing.Count == 0)
            {
                record.Rows = ToRowModels(incoming);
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
                existing.AddRange(incoming);
                record.Rows = ToRowModels(existing);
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

            record.Rows = ToRowModels(merged);
        }

        private enum RowRelation
        {
            Conflict,
            Match,
            StrongMatch,
        }

        /// <summary>比较两行是否对齐一致：任一列为通配（? / C）时跳过；至少一列同为物品 token 才算强匹配。</summary>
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

        /// <summary>逐列合并同一行：确定值（E / 物品）优先于通配（? / C）。</summary>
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
                    // 两个确定值冲突：对齐阶段已排除，保留已有值兜底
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

        private static List<InventoryChestRow> ToRowModels(List<List<string>> rows)
        {
            var list = new List<InventoryChestRow>(rows.Count);
            foreach (List<string> row in rows)
                list.Add(new InventoryChestRow { Tokens = new List<string>(row) });
            return list;
        }

        /// <summary>去掉首尾不含任何已识别物品的行（滚动动画 / 遮挡产生的无效行）。</summary>
        private static void TrimEmptyEdgeRows(List<InventoryChestRow> rows)
        {
            int start = 0;
            int end = rows.Count - 1;
            while (start <= end && !RowHasItem(rows[start])) start++;
            while (end >= start && !RowHasItem(rows[end])) end--;
            if (start == 0 && end == rows.Count - 1) return;

            var trimmed = new List<InventoryChestRow>(Math.Max(0, end - start + 1));
            for (int i = start; i <= end; i++) trimmed.Add(rows[i]);
            rows.Clear();
            rows.AddRange(trimmed);
        }

        private static bool RowHasItem(InventoryChestRow? row)
        {
            if (row?.Tokens == null) return false;
            foreach (string token in row.Tokens)
            {
                if (IsItemToken(token)) return true;
            }
            return false;
        }

        // ===== 汇总 =====

        private InventoryLedgerSummary BuildSummaryLocked()
        {
            var builders = new Dictionary<string, RowBuilder>(StringComparer.Ordinal);
            var sources = new List<InventorySourceSummary>();
            var chestSummaries = new List<InventoryChestSummary>();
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

            // 储物箱：每个箱号一条记录，全部累加；识别时间取最新一箱
            int chestTotal = 0;
            int chestStacks = 0;
            DateTime latest = DateTime.MinValue;
            string chestLabel = "";

            var orderedChests = _data.Chests.Where(c => c != null).OrderBy(c => c.Id).ToList();
            foreach (InventoryChestRecord chest in orderedChests)
            {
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

                if (boxStacks == 0) continue;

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
                });
            }

            rows.Sort((a, c) =>
            {
                int cmp = c.Total.CompareTo(a.Total);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.CanonicalName, c.CanonicalName);
            });

            return new InventoryLedgerSummary
            {
                Rows = rows,
                Sources = sources,
                Chests = chestSummaries,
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

        private void SaveLocked()
        {
            if (!JsonFile.Save(_path, _data, out _, out string? error))
                _log.Warning("物品识别", $"保存物品账本失败（{_path}）：{error}");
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

            data.Chests ??= new List<InventoryChestRecord>();
            data.Chests.RemoveAll(c => c == null);
            foreach (InventoryChestRecord chest in data.Chests)
            {
                chest.Rows ??= new List<InventoryChestRow>();
                chest.Rows.RemoveAll(r => r == null);
                foreach (InventoryChestRow row in chest.Rows)
                    row.Tokens ??= new List<string>();
            }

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

            // 旧格式 v2（无箱号的储物箱批次）→ 每批转为独立箱号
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
                        Rows = RowsFromStacks(batch.Stacks),
                    };
                    data.Chests.Add(record);
                }
                data.NextChestId = nextId;
                data.ChestBatches = null;
            }

            // 箱号计数器至少大于已用箱号
            int minimumNext = data.NextChestId < 1 ? 1 : data.NextChestId;
            foreach (InventoryChestRecord chest in data.Chests)
                if (chest.Id >= minimumNext) minimumNext = chest.Id + 1;
            data.NextChestId = minimumNext;

            _data = data;
        }

        /// <summary>旧批次（带 Row/Col 的堆叠列表）转成行 token 序列。</summary>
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
