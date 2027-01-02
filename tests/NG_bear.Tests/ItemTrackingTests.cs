using NG_bear.core.Inventory;
using NG_bear.core.Logging;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace NG_bear.Tests
{
    /// <summary>物品追踪服务（纯视觉模式需求材料清单 / 画面高亮）与可扩展分类。</summary>
    public class ItemTrackingTests : IDisposable
    {
        private readonly string _dir;
        private readonly InventoryCatalog _catalog;
        private readonly TrackingTestLog _log = new();

        public ItemTrackingTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "ng_bear_tracking_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _catalog = new InventoryCatalog(Path.Combine(AppContext.BaseDirectory, "Assets", "Inventory", "item_names.json"));
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { /* 忽略 */ }
        }

        [Fact]
        public void AddResolve_PersistAndReload_Works()
        {
            string path = Path.Combine(_dir, "item_tracking.json");
            var service = new ItemTrackingService(path, _catalog, _log);

            Assert.True(service.AddOrUpdate("铁锭", 64));
            Assert.True(_catalog.TryResolve("铁锭", out string canonical, out string display));
            Assert.True(service.IsTracked(canonical));
            Assert.Equal(64, service.GetRequired(canonical));

            // 重启后从文件恢复
            var reloaded = new ItemTrackingService(path, _catalog, _log);
            TrackedItem item = Assert.Single(reloaded.GetItems());
            Assert.Equal(canonical, item.CanonicalName);
            Assert.Equal(display, item.DisplayName);
            Assert.Equal(64, item.RequiredQuantity);

            Assert.True(reloaded.Remove(canonical));
            Assert.Empty(reloaded.GetItems());
            Assert.False(reloaded.IsTracked(canonical));
        }

        [Fact]
        public void AddUnknownItem_ReturnsFalse()
        {
            var service = new ItemTrackingService(Path.Combine(_dir, "item_tracking.json"), _catalog, _log);
            Assert.False(service.AddOrUpdate("绝对不存在的物品名XYZ", 10));
            Assert.False(service.AddOrUpdate("铁锭", 0));
            Assert.Empty(service.GetItems());
        }

        [Fact]
        public void AddOrUpdateCanonical_WorksForCatalogListClick()
        {
            var service = new ItemTrackingService(Path.Combine(_dir, "item_tracking.json"), _catalog, _log);
            Assert.True(_catalog.TryResolve("铁锭", out string canonical, out string display));

            Assert.True(service.AddOrUpdateCanonical(canonical, 12));
            TrackedItem item = Assert.Single(service.GetItems());
            Assert.Equal(canonical, item.CanonicalName);
            Assert.Equal(display, item.DisplayName);
            Assert.Equal(12, item.RequiredQuantity);

            Assert.True(service.AddOrUpdateCanonical(canonical, 20));
            Assert.Equal(20, service.GetRequired(canonical));
            Assert.False(service.AddOrUpdateCanonical(canonical, 0));
        }

        [Fact]
        public void UpdateVisibleScan_HighlightsTrackedCellsAndReportsGap()
        {
            var service = new ItemTrackingService(Path.Combine(_dir, "item_tracking.json"), _catalog, _log);
            Assert.True(service.AddOrUpdate("铁锭", 100));
            Assert.True(_catalog.TryResolve("铁锭", out string canonical, out _));

            var result = new InventoryScanResult
            {
                Panel = InventoryPanelKind.Chest,
                ScannedAt = DateTime.Now,
                Grids = new[]
                {
                    new InventoryGridScan
                    {
                        GridId = "chest_right",
                        SourceKey = InventoryLedger.ChestSource,
                        SourceLabel = "储物箱",
                        Cells = new[]
                        {
                            new InventoryCellResult
                            {
                                Row = 0, Col = 0, Left = 100, Top = 200, Width = 80, Height = 80,
                                Status = InventoryCellStatus.Ok,
                                CanonicalName = canonical,
                                Quantity = 40,
                            },
                            new InventoryCellResult
                            {
                                Row = 0, Col = 1, Left = 180, Top = 200, Width = 80, Height = 80,
                                Status = InventoryCellStatus.Ok,
                                CanonicalName = "other_item.png",
                                Quantity = 99,
                            },
                        },
                    },
                },
            };

            service.UpdateVisibleScan(InventoryPanelKind.Chest, result, 1920, 1080);

            ItemTrackingSummary summary = service.GetSummary();
            ItemTrackingSummaryRow row = Assert.Single(summary.Rows);
            Assert.Equal(100, row.RequiredQuantity);
            Assert.Equal(40, row.VisibleQuantity);
            Assert.Equal(60, row.Gap);
            Assert.True(row.Found);

            TrackedCellHighlight highlight = Assert.Single(summary.Highlights);
            Assert.Equal(canonical, highlight.CanonicalName);
            Assert.Equal(100, highlight.Left);
            Assert.Equal(200, highlight.Top);
            Assert.Equal(80, highlight.Width);
            Assert.Equal(80, highlight.Height);
            Assert.Equal(1, summary.MatchedCells);

            service.ClearVisible();
            Assert.Empty(service.GetSummary().Highlights);
            Assert.Equal(0, service.GetSummary().Rows.Single().VisibleQuantity);
        }

        [Fact]
        public void Categories_IncludeTrackingCategoryAndAreExtensible()
        {
            var tracking = new ItemTrackingService(Path.Combine(_dir, "item_tracking.json"), _catalog, _log);
            Assert.True(tracking.AddOrUpdate("铁锭", 10));
            Assert.True(_catalog.TryResolve("铁锭", out string trackedName, out _));
            string normalName = _catalog.AllItems().Select(i => i.Key)
                .First(k => k != trackedName);

            var categories = new InventoryCategoryService();
            categories.RegisterProvider(new CatalogCategoryProvider());
            categories.RegisterProvider(new TrackingCategoryProvider(tracking));

            Assert.Contains(categories.GetCategories(), c => c.Id == InventoryCategoryService.AllCategoryId);
            Assert.Contains(categories.GetCategories(), c => c.Id == "tracked");
            Assert.Equal("tracked", categories.ResolveCategoryId(trackedName));
            Assert.NotEqual("tracked", categories.ResolveCategoryId(normalName));

            // 后续功能可注册自己的分类提供者
            categories.RegisterProvider(new TestCategoryProvider());
            Assert.Contains(categories.GetCategories(), c => c.Id == "future");
            Assert.Equal("future", categories.ResolveCategoryId(normalName));
        }

        private sealed class TestCategoryProvider : IInventoryCategoryProvider
        {
            public System.Collections.Generic.IEnumerable<InventoryCategory> GetCategories()
            {
                yield return new InventoryCategory("future", "后续功能分类", 5);
            }

            public string? ResolveCategoryId(string canonicalName) => "future";
        }

        private sealed class TrackingTestLog : ILogService
        {
            public System.Collections.ObjectModel.ObservableCollection<LogEntry> Logs { get; } = new();
            public event Action? LogAdded { add { } remove { } }

            public void Log(LogLevel level, string module, string message) { }
            public void Info(string module, string message) { }
            public void Action(string module, string message) { }
            public void Warning(string module, string message) { }
            public void Error(string module, string message) { }
            public void Detail(string module, string message) { }
        }
    }
}
