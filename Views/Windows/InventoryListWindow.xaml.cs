using NG_bear.core.Inventory;
using NG_bear.Views.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Windows
{
    /// <summary>
    /// 「物品清单」窗口：物品识别的录入清单（初版仓库系统）。
    /// 展示背包当前快照与已识别储物箱（多箱累加）的物品汇总：图标、游戏内中文名、贴图名、类别、
    /// 总数、99/组备注、来源拆分与占比；账本变化或图集加载完成时自动刷新。
    /// </summary>
    public partial class InventoryListWindow : FluentWindow
    {
        private readonly InventoryRecognitionService _service;
        private readonly ObservableCollection<InventoryListRow> _rows = new();
        private bool _refreshQueued;

        public InventoryListWindow(InventoryRecognitionService service)
        {
            InitializeComponent();

            _service = service;
            ItemList.ItemsSource = _rows;

            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _service.Ledger.Changed += OnDataChanged;
            _service.StateChanged += OnDataChanged;
            RefreshAll();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _service.Ledger.Changed -= OnDataChanged;
            _service.StateChanged -= OnDataChanged;
        }

        private void OnDataChanged()
        {
            if (_refreshQueued) return;
            _refreshQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _refreshQueued = false;
                RefreshAll();
            }));
        }

        private void RefreshAll()
        {
            InventoryLedgerSummary summary = _service.Ledger.Summarize();

            _rows.Clear();
            foreach (InventoryLedgerRow row in summary.Rows)
                _rows.Add(InventoryListRow.From(row, _service.Atlas));

            if (summary.Rows.Count == 0)
            {
                SummaryText.Text = "已录入 0 种物品，共 0 件";
                EmptyHint.Visibility = Visibility.Visible;
            }
            else
            {
                SummaryText.Text = $"已录入 {summary.TotalKinds} 种物品，共 {summary.TotalQuantity} 件";
                EmptyHint.Visibility = Visibility.Collapsed;
            }

            string sourcesText = summary.Sources.Count == 0
                ? "尚未识别：打开背包或储物箱，点击弹出的「识别」按钮（或在实时触发页开启自动识别）。"
                : string.Join("    ·    ", summary.Sources.Select(s => FormatSource(s, summary.Chests)));

            // 身份不确定 / 快照不完整的观察不计入已确认库存，单独提示
            if (summary.Pending.Count > 0)
                sourcesText += $"    待确认观察 {summary.Pending.Count} 次（{summary.PendingTotalQuantity} 件，未计入已确认库存）";

            SourcesText.Text = sourcesText;

            FooterText.Text = _service.StatusText;
        }

        /// <summary>来源摘要文本：背包显示当前快照；储物箱显示已累加的箱数、各箱号件数与最新识别时间。</summary>
        private static string FormatSource(InventorySourceSummary s, IReadOnlyList<InventoryChestSummary> chests)
        {
            if (s.Key != InventoryLedger.ChestSource || chests.Count == 0 || s.BatchCount <= 0)
                return $"{s.Label}：{s.TotalQuantity} 件 / {s.StackCount} 格（{s.ScannedAt:HH:mm:ss} 识别）";

            string boxes = string.Join("、", chests.Select(c => $"#{c.Id} {c.TotalQuantity} 件"));
            string time = chests.Count > 1 ? $"最新 {s.ScannedAt:HH:mm:ss} 识别" : $"{s.ScannedAt:HH:mm:ss} 识别";
            return $"{s.Label} {s.BatchCount} 箱（{boxes}）：{s.TotalQuantity} 件 / {s.StackCount} 格（{time}）";
        }

        private void OnClearClick(object sender, RoutedEventArgs e)
        {
            if (_service.Ledger.Summarize().Rows.Count == 0) return;

            bool confirmed = MessageDialog.Show(
                this,
                "清空物品清单",
                "确定清空已录入的背包 / 储物箱物品清单吗？此操作不会影响游戏内物品。",
                MessageDialogButtons.Confirm,
                MessageDialogIcon.Warning,
                "清空");
            if (!confirmed) return;

            _service.Ledger.Clear();
        }
    }

    /// <summary>物品清单的一行（仅供界面绑定）。</summary>
    public sealed class InventoryListRow
    {
        public ImageSource? Icon { get; init; }
        public string DisplayName { get; init; } = "";
        public string TextureLabel { get; init; } = "";
        public string Category { get; init; } = "";
        public string TotalText { get; init; } = "";
        public string GroupNote { get; init; } = "";
        public string SourceText { get; init; } = "";
        public string StacksText { get; init; } = "";
        public string ShareText { get; init; } = "";

        public static InventoryListRow From(InventoryLedgerRow row, InventoryAtlas atlas)
        {
            ImageSource? icon = null;
            try
            {
                int tileIndex = atlas.FindTileIndex(row.CanonicalName);
                if (tileIndex >= 0)
                    icon = atlas.GetTileBitmap(tileIndex);
            }
            catch
            {
                // 图集未加载时不显示图标，其它列照常展示
            }

            return new InventoryListRow
            {
                Icon = icon,
                DisplayName = row.DisplayName,
                TextureLabel = row.TextureLabel,
                Category = row.Category,
                TotalText = row.Total.ToString("N0"),
                GroupNote = row.GroupNote,
                SourceText = row.SourceText,
                StacksText = row.StacksText,
                ShareText = row.ShareText,
            };
        }
    }
}
