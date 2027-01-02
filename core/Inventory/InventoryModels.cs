using System;
using System.Collections.Generic;

namespace NG_bear.core.Inventory
{
    /// <summary>当前画面上检测到的可识别界面。</summary>
    public enum InventoryPanelKind
    {
        None = 0,
        /// <summary>独立打开的「我的背包」（9 列 × 4 行）。</summary>
        Bag,
        /// <summary>容器界面：左侧「精灵背包」5×4 + 右侧「储物箱」4 列（可滚动）。</summary>
        Chest,
    }

    /// <summary>单格识别结论，语义与原始原型保持一致。</summary>
    public enum InventoryCellStatus
    {
        Empty = 0,
        /// <summary>顶边亮线过低：被 tooltip / 遮挡物挡住，不参与统计。</summary>
        Covered,
        Ok,
        /// <summary>两个贴图几乎相同（同图别名），名称形如 "A / B"。</summary>
        Alias,
        Unknown,
    }

    /// <summary>单格识别结果（名称 / 分数 / 是否特殊底色等）。</summary>
    public sealed class InventoryCellMatch
    {
        public InventoryCellStatus Status { get; init; }
        public string Name { get; init; } = "";
        public string AltName { get; init; } = "";
        public float Score { get; init; }
        public float Margin { get; init; }
        public float ColorScore { get; init; }
        public float ColorMargin { get; init; }
        public bool Fallback { get; init; }
        public bool Special { get; init; }
    }

    /// <summary>单个格子的完整扫描记录（含数量 OCR）。</summary>
    public sealed class InventoryCellResult
    {
        public int Row { get; init; }
        public int Col { get; init; }
        /// <summary>格子左上角在捕获帧中的像素坐标（Top / Left）与宽高（高亮浮窗定位用）。</summary>
        public int Left { get; init; }
        public int Top { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public InventoryCellStatus Status { get; init; }
        public string Name { get; init; } = "";
        public string AltName { get; init; } = "";
        /// <summary>别名归一后的规范贴图名；仅识别成功的格子有值。</summary>
        public string CanonicalName { get; init; } = "";
        public float Score { get; init; }
        public float Margin { get; init; }
        public float ColorScore { get; init; }
        public float ColorMargin { get; init; }
        public bool Fallback { get; init; }
        public bool Special { get; init; }
        public int? Quantity { get; init; }
        public string QuantityText { get; init; } = "";
        public bool QuantityUnsure { get; init; }
    }

    /// <summary>一个网格（一块物品栏）的扫描结果。</summary>
    public sealed class InventoryGridScan
    {
        /// <summary>布局标识：bag / chest_left / chest_right。</summary>
        public string GridId { get; init; } = "";
        /// <summary>账本来源键：bag（背包）/ chest（储物箱）。</summary>
        public string SourceKey { get; init; } = "";
        public string SourceLabel { get; init; } = "";
        /// <summary>true 表示这份行序列是拼接后的权威网格（直接替换会话行，不再按行合并去重）。</summary>
        public bool ReplaceRows { get; init; }
        /// <summary>true 表示已经拼齐整个储物箱最大 30 格，可直接提交完整快照。</summary>
        public bool IsFullGrid { get; init; }
        public IReadOnlyList<InventoryCellResult> Cells { get; init; } = Array.Empty<InventoryCellResult>();

        public int RecognizedCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Cells.Count; i++)
                {
                    InventoryCellResult c = Cells[i];
                    if (c.Status is InventoryCellStatus.Ok or InventoryCellStatus.Alias && c.Quantity.HasValue)
                        n++;
                }
                return n;
            }
        }
    }

    /// <summary>一次识别的汇总结果。</summary>
    public sealed class InventoryScanResult
    {
        public InventoryPanelKind Panel { get; init; }
        public DateTime ScannedAt { get; init; }
        public IReadOnlyList<InventoryGridScan> Grids { get; init; } = Array.Empty<InventoryGridScan>();
        public int UnknownCells { get; init; }
        public int CoveredCells { get; init; }
        public double ElapsedMs { get; init; }
    }

    /// <summary>账本里的一条堆叠记录（来源 + 格子 + 数量）。</summary>
    public sealed class InventoryStackEntry
    {
        public string Name { get; set; } = "";
        public int Row { get; set; }
        public int Col { get; set; }
        public int Quantity { get; set; }
    }

    /// <summary>某个来源（背包 / 储物箱）最近一次扫描的快照。</summary>
    public sealed class InventorySourceSnapshot
    {
        public string Label { get; set; } = "";
        public DateTime ScannedAt { get; set; }
        public List<InventoryStackEntry> Stacks { get; set; } = new();
    }

    /// <summary>物品清单的一行（跨来源汇总后的结果）。</summary>
    public sealed class InventoryLedgerRow
    {
        public string CanonicalName { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string TextureLabel { get; init; } = "";
        public string Category { get; init; } = "";
        public int Total { get; init; }
        public string GroupNote { get; init; } = "";
        public int BagQty { get; init; }
        public int ChestQty { get; init; }
        public int StackCount { get; init; }
        public string SourceText { get; init; } = "";
        public string StacksText { get; init; } = "";
        public string ShareText { get; init; } = "";
        /// <summary>该物品库存最近一次发生增减的时间（用于「按最新」排序；从未变动过为 DateTime.MinValue）。</summary>
        public DateTime LastUpdatedAt { get; init; }
    }
}
