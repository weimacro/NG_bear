using NG_bear.core.Inventory;
using NG_bear.core.Window;
using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using static NG_bear.core.Platform.NativeMethods;

namespace NG_bear.Views.Windows
{
    /// <summary>
    /// 打开储物箱时显示在游戏画面左侧的「已有库存」HUD。
    /// 展示账本中已确认的库存清单（物品 / 数量 / 99 组备注），账本变化（拿放材料后重新识别）时实时刷新。
    /// 独立顶层窗口（HUD 样式、不抢焦点），定位与显隐由 InventoryOverlayCoordinator 驱动。
    /// </summary>
    public partial class InventoryStockHudWindow : Window
    {
        private readonly IWindowManager _windowManager;
        private readonly InventoryRecognitionService _service;
        private readonly ObservableCollection<StockRow> _rows = new();

        private bool _visible;
        private bool _refreshQueued;
        private int _lastX = int.MinValue;
        private int _lastY = int.MinValue;

        public InventoryStockHudWindow(IWindowManager windowManager, InventoryRecognitionService service)
        {
            InitializeComponent();

            _windowManager = windowManager;
            _service = service;
            StockList.ItemsSource = _rows;

            _service.Ledger.Changed += OnLedgerChanged;
            _service.StateChanged += OnServiceStateChanged;
            Closed += OnClosed;
        }

        /// <summary>先 Show 一次拿句柄：设置 HUD 样式 / 不抢焦点，再隐藏等待检测结果。</summary>
        public void InitializeHidden()
        {
            InputMethod.SetIsInputMethodEnabled(this, false);

            if (!IsVisible) Show();

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                _windowManager.SetHudStyles(hwnd);
                _windowManager.SetNoActivate(hwnd, true);
            }

            Hide();
            _visible = false;
            Opacity = 1;
        }

        /// <summary>显示并按屏幕物理像素定位到游戏客户区左侧。</summary>
        public void ShowAt(int screenX, int screenY)
        {
            if (screenX != _lastX || screenY != _lastY)
            {
                if (!_visible) RefreshRows();
                _lastX = screenX;
                _lastY = screenY;

                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, screenX, screenY, 0, 0,
                        SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                }
            }

            if (!_visible)
            {
                Show();
                _visible = true;
                RefreshRows();
            }
        }

        /// <summary>收起 HUD（箱子关闭 / 切走窗口 / 拖动游戏窗口等）。</summary>
        public void HideHud()
        {
            if (!_visible && !IsVisible) return;

            _visible = false;
            _lastX = int.MinValue;
            _lastY = int.MinValue;
            if (IsVisible) Hide();
        }

        private void OnLedgerChanged()
        {
            if (!_visible) return;
            ScheduleRefresh();
        }

        private void OnServiceStateChanged()
        {
            if (!_visible) return;
            ScheduleRefresh();
        }

        private void ScheduleRefresh()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            if (dispatcher.CheckAccess())
            {
                RefreshRows();
                return;
            }

            if (_refreshQueued) return;
            _refreshQueued = true;
            dispatcher.BeginInvoke(new Action(() =>
            {
                _refreshQueued = false;
                if (_visible) RefreshRows();
            }));
        }

        private void RefreshRows()
        {
            InventoryLedgerSummary summary = _service.Ledger.Summarize();

            _rows.Clear();
            foreach (InventoryLedgerRow row in summary.Rows)
            {
                string note = row.Total > 99 || row.GroupNote.Length > 0 ? row.GroupNote : "";
                _rows.Add(new StockRow
                {
                    Name = row.DisplayName,
                    QuantityText = "×" + row.Total,
                    Note = note,
                    NoteVisibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
                });
            }

            SummaryText.Text = summary.Rows.Count == 0
                ? "暂无已确认库存"
                : $"{summary.TotalKinds} 种 · 共 {summary.TotalQuantity} 件";

            if (summary.Pending.Count > 0)
            {
                PendingText.Visibility = Visibility.Visible;
                PendingText.Text = $"待确认观察 {summary.Pending.Count} 次（{summary.PendingTotalQuantity} 件），可在「物品清单」中确认";
            }
            else
            {
                PendingText.Visibility = Visibility.Collapsed;
            }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _service.Ledger.Changed -= OnLedgerChanged;
            _service.StateChanged -= OnServiceStateChanged;
        }
    }

    /// <summary>库存 HUD 的一行（仅供界面绑定）。</summary>
    public sealed class StockRow
    {
        public string Name { get; init; } = "";
        public string QuantityText { get; init; } = "";
        public string Note { get; init; } = "";
        public Visibility NoteVisibility { get; init; } = Visibility.Collapsed;
    }
}
