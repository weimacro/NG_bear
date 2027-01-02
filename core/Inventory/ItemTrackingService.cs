using NG_bear.core.Logging;
using NG_bear.core.Platform;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Inventory
{
    /// <summary>一条追踪需求：需要的材料 + 需求数量。</summary>
    public sealed class TrackedItem
    {
        public string CanonicalName { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public int RequiredQuantity { get; set; }
    }

    /// <summary>追踪需求持久化数据。</summary>
    public sealed class ItemTrackingData
    {
        public int SchemaVersion { get; set; } = 1;
        public List<TrackedItem> Items { get; set; } = new();
    }

    /// <summary>当前画面里匹配到的一条需求材料格子（供游戏画面高亮框使用）。</summary>
    public sealed class TrackedCellHighlight
    {
        public string CanonicalName { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public int RequiredQuantity { get; init; }
        public int Left { get; init; }
        public int Top { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
    }

    /// <summary>HUD 控制台追踪页的一行汇总。</summary>
    public sealed class ItemTrackingSummaryRow
    {
        public string CanonicalName { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public int RequiredQuantity { get; init; }
        public int VisibleQuantity { get; init; }
        public int Gap { get; init; }
        public bool Found => VisibleQuantity > 0;
    }

    public sealed class ItemTrackingSummary
    {
        public IReadOnlyList<ItemTrackingSummaryRow> Rows { get; init; } = Array.Empty<ItemTrackingSummaryRow>();
        public IReadOnlyList<TrackedCellHighlight> Highlights { get; init; } = Array.Empty<TrackedCellHighlight>();
        public int FrameWidth { get; init; }
        public int FrameHeight { get; init; }
        public int MatchedCells { get; init; }
    }

    /// <summary>
    /// 物品追踪服务：持久化「需要的材料 + 数量」清单，并把当前画面识别到的匹配格子提供给
    /// HUD 控制台（追踪页）与游戏画面高亮浮窗。纯视觉模式下使用，不写入仓库账本。
    /// </summary>
    public sealed class ItemTrackingService
    {
        private readonly string _path;
        private readonly InventoryCatalog _catalog;
        private readonly InventoryAtlas? _atlas;
        private readonly ILogService _log;
        private readonly object _sync = new();

        private ItemTrackingData _data = new();
        private readonly Dictionary<string, int> _visibleQuantities = new(StringComparer.Ordinal);
        private List<TrackedCellHighlight> _highlights = new();
        private int _frameWidth;
        private int _frameHeight;

        public event Action? Changed;
        public event Action? VisibleChanged;

        public ItemTrackingService(string path, InventoryCatalog catalog, ILogService log, InventoryAtlas? atlas = null)
        {
            _path = path;
            _catalog = catalog;
            _log = log;
            _atlas = atlas;
            Load();
        }

        public InventoryCatalog Catalog => _catalog;

        /// <summary>物品图集（HUD 控制台追踪页显示物品图标）。</summary>
        public InventoryAtlas? Atlas => _atlas;

        public IReadOnlyList<TrackedItem> GetItems()
        {
            lock (_sync)
            {
                return _data.Items
                    .Where(i => i != null && !string.IsNullOrEmpty(i.CanonicalName) && i.RequiredQuantity > 0)
                    .Select(i => new TrackedItem
                    {
                        CanonicalName = i.CanonicalName,
                        DisplayName = i.DisplayName,
                        RequiredQuantity = i.RequiredQuantity,
                    })
                    .ToList();
            }
        }

        public bool IsTracked(string canonicalName)
        {
            if (string.IsNullOrEmpty(canonicalName)) return false;
            lock (_sync)
            {
                return _data.Items.Any(i => i != null && i.CanonicalName == canonicalName);
            }
        }

        public int GetRequired(string canonicalName)
        {
            if (string.IsNullOrEmpty(canonicalName)) return 0;
            lock (_sync)
            {
                TrackedItem? item = _data.Items.FirstOrDefault(i => i != null && i.CanonicalName == canonicalName);
                return item?.RequiredQuantity ?? 0;
            }
        }

        /// <summary>添加或更新需求材料；支持中文名 / 贴图名 / 贴图短名。返回 false 表示找不到物品或数量非法。</summary>
        public bool AddOrUpdate(string query, int requiredQuantity)
        {
            if (requiredQuantity <= 0) return false;
            if (!_catalog.TryResolve(query, out string canonical, out string display)) return false;

            string? saveError = null;
            lock (_sync)
            {
                TrackedItem? existing = _data.Items.FirstOrDefault(i => i != null && i.CanonicalName == canonical);
                if (existing == null)
                {
                    _data.Items.Add(new TrackedItem
                    {
                        CanonicalName = canonical,
                        DisplayName = display,
                        RequiredQuantity = requiredQuantity,
                    });
                }
                else
                {
                    existing.DisplayName = display;
                    existing.RequiredQuantity = requiredQuantity;
                }
                saveError = SaveLocked();
            }

            LogIfError(saveError);
            Changed?.Invoke();
            return true;
        }

        /// <summary>按已解析的规范贴图名添加/更新（HUD 物品列表点击添加使用）。</summary>
        public bool AddOrUpdateCanonical(string canonicalName, int requiredQuantity)
        {
            if (string.IsNullOrEmpty(canonicalName) || requiredQuantity <= 0) return false;
            string canonical = InventoryCatalog.CanonicalName(canonicalName);
            string display = _catalog.DisplayName(canonical);

            string? saveError = null;
            lock (_sync)
            {
                TrackedItem? existing = _data.Items.FirstOrDefault(i => i != null && i.CanonicalName == canonical);
                if (existing == null)
                {
                    _data.Items.Add(new TrackedItem
                    {
                        CanonicalName = canonical,
                        DisplayName = display,
                        RequiredQuantity = requiredQuantity,
                    });
                }
                else
                {
                    existing.DisplayName = display;
                    existing.RequiredQuantity = requiredQuantity;
                }
                saveError = SaveLocked();
            }

            LogIfError(saveError);
            Changed?.Invoke();
            return true;
        }

        public bool Remove(string canonicalName)
        {
            if (string.IsNullOrEmpty(canonicalName)) return false;
            bool removed;
            string? saveError = null;
            lock (_sync)
            {
                removed = _data.Items.RemoveAll(i => i != null && i.CanonicalName == canonicalName) > 0;
                if (removed) saveError = SaveLocked();
            }

            if (!removed) return false;
            LogIfError(saveError);
            Changed?.Invoke();
            return true;
        }

        public void Clear()
        {
            string? saveError = null;
            lock (_sync)
            {
                if (_data.Items.Count == 0) return;
                _data.Items.Clear();
                saveError = SaveLocked();
            }
            LogIfError(saveError);
            Changed?.Invoke();
        }

        /// <summary>
        /// 用当前可见画面识别结果刷新追踪命中：只记录匹配需求材料的格子，
        /// 供高亮浮窗与 HUD 控制台显示；不写入仓库账本。
        /// </summary>
        public void UpdateVisibleScan(InventoryPanelKind panel, InventoryScanResult result, int frameWidth, int frameHeight)
        {
            var visible = new Dictionary<string, int>(StringComparer.Ordinal);
            var highlights = new List<TrackedCellHighlight>();

            lock (_sync)
            {
                foreach (InventoryGridScan grid in result.Grids)
                {
                    foreach (InventoryCellResult cell in grid.Cells)
                    {
                        if (cell.Status is not (InventoryCellStatus.Ok or InventoryCellStatus.Alias)) continue;
                        if (!cell.Quantity.HasValue || string.IsNullOrEmpty(cell.CanonicalName)) continue;

                        TrackedItem? tracked = _data.Items.FirstOrDefault(i => i != null && i.CanonicalName == cell.CanonicalName);
                        if (tracked == null) continue;

                        visible.TryGetValue(cell.CanonicalName, out int sum);
                        visible[cell.CanonicalName] = sum + cell.Quantity.Value;

                        highlights.Add(new TrackedCellHighlight
                        {
                            CanonicalName = cell.CanonicalName,
                            DisplayName = string.IsNullOrEmpty(tracked.DisplayName)
                                ? _catalog.DisplayName(cell.CanonicalName)
                                : tracked.DisplayName,
                            RequiredQuantity = tracked.RequiredQuantity,
                            Left = cell.Left,
                            Top = cell.Top,
                            Width = cell.Width,
                            Height = cell.Height,
                        });
                    }
                }

                _visibleQuantities.Clear();
                foreach (KeyValuePair<string, int> pair in visible) _visibleQuantities[pair.Key] = pair.Value;
                _highlights = highlights;
                _frameWidth = frameWidth;
                _frameHeight = frameHeight;
            }

            VisibleChanged?.Invoke();
        }

        public void ClearVisible()
        {
            bool changed;
            lock (_sync)
            {
                changed = _highlights.Count > 0 || _visibleQuantities.Count > 0;
                _highlights = new List<TrackedCellHighlight>();
                _visibleQuantities.Clear();
                _frameWidth = 0;
                _frameHeight = 0;
            }

            if (changed) VisibleChanged?.Invoke();
        }

        public ItemTrackingSummary GetSummary()
        {
            lock (_sync)
            {
                var rows = new List<ItemTrackingSummaryRow>();
                foreach (TrackedItem item in _data.Items)
                {
                    if (item == null || string.IsNullOrEmpty(item.CanonicalName)) continue;
                    _visibleQuantities.TryGetValue(item.CanonicalName, out int visible);
                    rows.Add(new ItemTrackingSummaryRow
                    {
                        CanonicalName = item.CanonicalName,
                        DisplayName = string.IsNullOrEmpty(item.DisplayName) ? _catalog.DisplayName(item.CanonicalName) : item.DisplayName,
                        RequiredQuantity = item.RequiredQuantity,
                        VisibleQuantity = visible,
                        Gap = Math.Max(0, item.RequiredQuantity - visible),
                    });
                }

                return new ItemTrackingSummary
                {
                    Rows = rows,
                    Highlights = _highlights.ToList(),
                    FrameWidth = _frameWidth,
                    FrameHeight = _frameHeight,
                    MatchedCells = _highlights.Count,
                };
            }
        }

        private string? SaveLocked()
            => JsonFile.Save(_path, _data, out _, out string? error) ? null : error;

        private void Load()
        {
            ItemTrackingData? data = JsonFile.Load<ItemTrackingData>(_path, out _, out string? error);
            if (error != null)
            {
                string? backup = JsonFile.Quarantine(_path);
                _log.Warning("物品追踪",
                    backup == null
                        ? $"读取物品追踪清单失败，已使用空清单：{error}"
                        : $"读取物品追踪清单失败，已使用空清单（损坏文件备份为 {backup}）：{error}");
                return;
            }
            if (data == null) return;

            data.Items ??= new List<TrackedItem>();
            foreach (TrackedItem item in data.Items)
            {
                if (item == null || string.IsNullOrEmpty(item.CanonicalName)) continue;
                item.CanonicalName = InventoryCatalog.CanonicalName(item.CanonicalName);
                if (string.IsNullOrEmpty(item.DisplayName))
                    item.DisplayName = _catalog.DisplayName(item.CanonicalName);
                if (item.RequiredQuantity < 1) item.RequiredQuantity = 1;
            }
            _data = data;
        }

        private void LogIfError(string? error)
        {
            if (error != null) _log.Error("物品追踪", $"保存物品追踪清单失败（{_path}）：{error}");
        }
    }
}
