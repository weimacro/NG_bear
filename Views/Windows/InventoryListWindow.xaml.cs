using NG_bear.core.Inventory;
using NG_bear.Views.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Windows
{
    /// <summary>
    /// 「物品清单」窗口：物品识别的录入清单（初版仓库系统）。
    /// 表格展示（图标 + 名称 + 数量，数量附 99/组备注），支持搜索、排序（按类型 / 按数量 / 按最新，升序 / 降序）、
    /// 待确认观察手动处理，以及清单日志（仓库物品增加 / 减少记录，带日期）。
    /// 账本变化或图集加载完成时自动刷新。
    /// </summary>
    public partial class InventoryListWindow : FluentWindow
    {
        private readonly InventoryRecognitionService _service;
        private readonly ObservableCollection<InventoryListRow> _rows = new();
        private readonly ObservableCollection<InventoryPendingRow> _pendingRows = new();
        private readonly ObservableCollection<InventoryJournalRow> _journalRows = new();
        private readonly List<InventoryListRow> _allRows = new();
        private bool _refreshQueued;
        private bool _initialized;
        private bool _sortDescending = true;
        private string _selectedCategoryId = InventoryCategoryService.AllCategoryId;
        private bool _syncCategory;

        public InventoryListWindow(InventoryRecognitionService service)
        {
            InitializeComponent();

            _service = service;
            ItemList.ItemsSource = _rows;
            PendingList.ItemsSource = _pendingRows;
            JournalList.ItemsSource = _journalRows;
            _initialized = true;

            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _service.Ledger.Changed += OnDataChanged;
            _service.StateChanged += OnDataChanged;
            if (_service.Tracking != null) _service.Tracking.Changed += OnDataChanged;
            RefreshAll();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _service.Ledger.Changed -= OnDataChanged;
            _service.StateChanged -= OnDataChanged;
            if (_service.Tracking != null) _service.Tracking.Changed -= OnDataChanged;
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

        // ===== 搜索 / 排序 =====

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_initialized) return;
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilterAndSort();
        }

        private void OnSortChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized) return;
            ApplyFilterAndSort();
        }

        private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _syncCategory) return;
            _selectedCategoryId = CategoryCombo.SelectedValue as string ?? InventoryCategoryService.AllCategoryId;
            ApplyFilterAndSort();
        }

        private void RefreshCategories()
        {
            if (_service.Categories == null) return;
            IReadOnlyList<InventoryCategory> categories = _service.Categories.GetCategories();
            _syncCategory = true;
            try
            {
                CategoryCombo.ItemsSource = categories;
                string target = categories.Any(c => c.Id == _selectedCategoryId)
                    ? _selectedCategoryId
                    : InventoryCategoryService.AllCategoryId;
                _selectedCategoryId = target;
                CategoryCombo.SelectedValue = target;
            }
            finally
            {
                _syncCategory = false;
            }
        }

        private void OnOrderClick(object sender, RoutedEventArgs e)
        {
            _sortDescending = !_sortDescending;
            OrderButton.Content = _sortDescending ? "降序 ↓" : "升序 ↑";
            ApplyFilterAndSort();
        }

        private string CurrentSortMode()
        {
            if (SortCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag) return tag;
            return "qty";
        }

        /// <summary>按搜索词过滤 + 按所选方式排序后刷新表格。</summary>
        private void ApplyFilterAndSort()
        {
            string keyword = SearchBox.Text?.Trim() ?? "";
            string mode = CurrentSortMode();

            IEnumerable<InventoryListRow> view = _allRows;
            if (keyword.Length > 0)
            {
                view = view.Where(r =>
                    r.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    r.SubText.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            }
            if (_selectedCategoryId != InventoryCategoryService.AllCategoryId && _service.Categories != null)
            {
                string categoryId = _selectedCategoryId;
                view = view.Where(r => string.Equals(
                    _service.Categories.ResolveCategoryId(r.CanonicalName),
                    categoryId,
                    StringComparison.Ordinal));
            }

            // 主排序键 + 名称次序兜底，保证顺序稳定
            IOrderedEnumerable<InventoryListRow> ordered = mode switch
            {
                "type" => _sortDescending
                    ? view.OrderByDescending(r => r.Category, StringComparer.CurrentCulture).ThenBy(r => r.DisplayName, StringComparer.CurrentCulture)
                    : view.OrderBy(r => r.Category, StringComparer.CurrentCulture).ThenBy(r => r.DisplayName, StringComparer.CurrentCulture),
                "latest" => _sortDescending
                    ? view.OrderByDescending(r => r.LastUpdatedAt).ThenByDescending(r => r.Total)
                    : view.OrderBy(r => r.LastUpdatedAt).ThenByDescending(r => r.Total),
                _ => _sortDescending
                    ? view.OrderByDescending(r => r.Total).ThenBy(r => r.DisplayName, StringComparer.CurrentCulture)
                    : view.OrderBy(r => r.Total).ThenBy(r => r.DisplayName, StringComparer.CurrentCulture),
            };

            _rows.Clear();
            foreach (InventoryListRow row in ordered) _rows.Add(row);

            // 空状态提示与筛选计数
            if (_allRows.Count == 0)
            {
                EmptyTitle.Text = "暂无已录入物品";
                EmptyDesc.Text = "打开背包或储物箱后点击弹出的「识别」按钮。";
                EmptyHint.Visibility = Visibility.Visible;
            }
            else if (_rows.Count == 0)
            {
                EmptyTitle.Text = "没有匹配的物品";
                EmptyDesc.Text = $"没有名称包含「{keyword}」的物品，换个关键词试试。";
                EmptyHint.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyHint.Visibility = Visibility.Collapsed;
            }

            if (_allRows.Count == 0)
            {
                FilterCountText.Text = "";
            }
            else if (keyword.Length > 0)
            {
                FilterCountText.Text = $"匹配 {_rows.Count} / {_allRows.Count} 种";
            }
            else
            {
                FilterCountText.Text = $"共 {_allRows.Count} 种";
            }
        }

        // ===== 刷新 =====

        private void RefreshAll()
        {
            InventoryLedgerSummary summary = _service.Ledger.Summarize();

            SummaryText.Text = $"已录入 {summary.TotalKinds} 种物品，共 {summary.TotalQuantity} 件";

            string sourcesText = summary.Sources.Count == 0
                ? "尚未识别：打开背包或储物箱，点击弹出的「识别」按钮（或在实时触发页开启自动识别）。"
                : string.Join("    ·    ", summary.Sources.Select(s => FormatSource(s, summary.Chests)));

            // 身份不确定的观察不计入已确认库存，单独提示
            if (summary.Pending.Count > 0)
                sourcesText += $"    待确认观察 {summary.Pending.Count} 次（{summary.PendingTotalQuantity} 件，未计入已确认库存）";

            SourcesText.Text = sourcesText;

            // 表格数据（保留搜索词、分类与排序方式，只重建源数据后再过滤排序）
            RefreshCategories();
            _allRows.Clear();
            foreach (InventoryLedgerRow row in summary.Rows)
                _allRows.Add(InventoryListRow.From(row, _service.Atlas, _service.Categories));
            ApplyFilterAndSort();

            // 待确认观察面板：可逐条手动确认入库 / 忽略
            _pendingRows.Clear();
            foreach (InventoryPendingSummary pending in summary.Pending)
                _pendingRows.Add(InventoryPendingRow.From(pending));
            if (_pendingRows.Count > 0)
            {
                PendingPanel.Visibility = Visibility.Visible;
                PendingTitle.Text = $"待确认观察（{summary.Pending.Count} 次，{summary.PendingTotalQuantity} 件，未计入已确认库存）";
            }
            else
            {
                PendingPanel.Visibility = Visibility.Collapsed;
            }

            // 清单日志（最新在上）
            _journalRows.Clear();
            foreach (InventoryJournalSummary entry in summary.Journal)
                _journalRows.Add(InventoryJournalRow.From(entry));
            JournalEmptyText.Visibility = _journalRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            FooterText.Text = _service.StatusText;
        }

        private void OnPendingActionClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not InventoryPendingAction action) return;

            if (action.Dismiss)
            {
                _service.Ledger.DismissPendingObservation(action.ObservationId);
                return;
            }

            string target = action.ChestId > 0
                ? $"归入储物箱 #{action.ChestId}（会覆盖该箱当前的库存快照）"
                : "作为新储物箱入库";
            bool confirmed = MessageDialog.Show(
                this,
                "确认入库",
                $"确定把这条待确认观察的物品{target}吗？",
                MessageDialogButtons.Confirm,
                MessageDialogIcon.Warning,
                "确认入库");
            if (!confirmed) return;

            int chestId = _service.Ledger.ConfirmPendingObservation(action.ObservationId, action.ChestId);
            if (chestId <= 0)
            {
                MessageDialog.Show(
                    this,
                    "无法确认",
                    "这条观察没有可提交的物品内容（可能未识别到任何物品），请改用「忽略」。",
                    MessageDialogButtons.Confirm,
                    MessageDialogIcon.Info,
                    "知道了");
            }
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

    /// <summary>待确认观察的一行（仅供界面绑定）。</summary>
    public sealed class InventoryPendingRow
    {
        public string ObservationId { get; init; } = "";
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public IReadOnlyList<InventoryPendingAction> Actions { get; init; } = Array.Empty<InventoryPendingAction>();

        public static InventoryPendingRow From(InventoryPendingSummary p)
        {
            var actions = new List<InventoryPendingAction>();

            if (p.StackCount > 0 && p.TotalQuantity > 0)
            {
                var candidates = p.CandidateChestIds.Where(id => id > 0).Distinct().Take(3).ToList();
                if (p.ChestId > 0 && !candidates.Contains(p.ChestId)) candidates.Insert(0, p.ChestId);

                if (candidates.Count == 0)
                {
                    actions.Add(new InventoryPendingAction
                    {
                        ObservationId = p.ObservationId,
                        Label = "确认为新箱",
                        ChestId = 0,
                    });
                }
                else
                {
                    foreach (int id in candidates)
                    {
                        actions.Add(new InventoryPendingAction
                        {
                            ObservationId = p.ObservationId,
                            Label = $"归入 #{id}",
                            ChestId = id,
                        });
                    }
                    if (candidates.Count > 1)
                    {
                        actions.Add(new InventoryPendingAction
                        {
                            ObservationId = p.ObservationId,
                            Label = "确认为新箱",
                            ChestId = 0,
                        });
                    }
                }
            }

            actions.Add(new InventoryPendingAction
            {
                ObservationId = p.ObservationId,
                Label = "忽略",
                Dismiss = true,
                Subtle = true,
            });

            string rowsNote = p.RowsComplete ? "内容已到箱底" : "快照不完整";
            string title = $"{p.ObservationId} · Session_{p.SessionId:000} · {p.StackCount} 格 / {p.TotalQuantity} 件（{rowsNote}）· {p.ObservedAt:HH:mm:ss}";
            string detail = $"原因：{ReasonText(p.Reason)}";
            if (p.CandidateChestIds.Count > 0)
                detail += " · 可能候选：" + string.Join("、", p.CandidateChestIds.Select(id => $"#{id}"));

            return new InventoryPendingRow
            {
                ObservationId = p.ObservationId,
                Title = title,
                Detail = detail,
                Actions = actions,
            };
        }

        private static string ReasonText(string reason) => reason switch
        {
            "IncompleteSnapshot" => "快照不完整：没看到箱子底部的空行，下方可能还有物品（滚动到底部重新识别即可自动确认）",
            "NoScanObserved" => "还没完成扫描",
            "InsufficientHistoryFrames" => "身份不确定：打开箱子前的历史画面不足",
            "TargetNotStable" => "身份不确定：打开箱子瞬间视角不稳定",
            "LowObservationConfidence" => "身份不确定：目标观察置信度不足",
            "InsufficientVisualEvidence" => "身份不确定：视觉证据不足",
            "AmbiguousCandidates" => "身份不确定：存在多个相似候选箱子",
            "PlayerPositionConflict" => "身份不确定：玩家坐标与已有箱子相距过远",
            "NoTargetObservation" or "InvalidObservationFeatures" => "身份不确定：没有有效的打开前目标观察",
            _ => string.IsNullOrEmpty(reason) ? "未知原因" : reason,
        };
    }

    /// <summary>待确认观察行上的一个操作按钮。</summary>
    public sealed class InventoryPendingAction
    {
        public string ObservationId { get; init; } = "";
        public string Label { get; init; } = "";
        public int ChestId { get; init; }
        public bool Dismiss { get; init; }
        public bool Subtle { get; init; }

        public Style? ButtonStyle => Subtle
            ? Application.Current?.TryFindResource("AppSubtleButton") as Style
            : Application.Current?.TryFindResource("AppSecondaryButton") as Style;
    }

    /// <summary>物品清单表格的一行（仅供界面绑定：图标 + 名称 + 数量）。</summary>
    public sealed class InventoryListRow
    {
        public ImageSource? Icon { get; init; }
        public string CanonicalName { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string SubText { get; init; } = "";
        public string Category { get; init; } = "";
        public int Total { get; init; }
        public string QuantityText { get; init; } = "";
        public string GroupNote { get; init; } = "";
        public Visibility GroupNoteVisibility { get; init; } = Visibility.Collapsed;
        public DateTime LastUpdatedAt { get; init; }

        public static InventoryListRow From(InventoryLedgerRow row, InventoryAtlas atlas, InventoryCategoryService? categories = null)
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

            string category = categories != null
                ? categories.ResolveDisplayName(categories.ResolveCategoryId(row.CanonicalName))
                : row.Category;
            string subText = string.IsNullOrEmpty(category) ? row.TextureLabel : $"{row.TextureLabel} · {category}";
            return new InventoryListRow
            {
                Icon = icon,
                CanonicalName = row.CanonicalName,
                DisplayName = row.DisplayName,
                SubText = subText,
                Category = category,
                Total = row.Total,
                QuantityText = row.Total.ToString("N0"),
                GroupNote = row.GroupNote,
                GroupNoteVisibility = string.IsNullOrEmpty(row.GroupNote) ? Visibility.Collapsed : Visibility.Visible,
                LastUpdatedAt = row.LastUpdatedAt,
            };
        }
    }

    /// <summary>清单日志的一行（仅供界面绑定）。</summary>
    public sealed class InventoryJournalRow
    {
        private static readonly Brush PositiveBrush = CreateFrozen(0x7A, 0xD1, 0x87);
        private static readonly Brush NegativeBrush = CreateFrozen(0xE6, 0x8A, 0x8A);

        public string TimeText { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string DeltaText { get; init; } = "";
        public string AfterText { get; init; } = "";
        public string Source { get; init; } = "";
        public Brush DeltaBrush { get; init; } = Brushes.Gray;

        public static InventoryJournalRow From(InventoryJournalSummary entry)
        {
            return new InventoryJournalRow
            {
                TimeText = entry.Timestamp == DateTime.MinValue ? "-" : entry.Timestamp.ToString("MM-dd HH:mm:ss"),
                DisplayName = entry.DisplayName,
                DeltaText = (entry.Delta > 0 ? "+" : "") + entry.Delta.ToString("N0"),
                AfterText = $"余 {entry.TotalAfter:N0}",
                Source = entry.Source,
                DeltaBrush = entry.Delta >= 0 ? PositiveBrush : NegativeBrush,
            };
        }

        private static Brush CreateFrozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
