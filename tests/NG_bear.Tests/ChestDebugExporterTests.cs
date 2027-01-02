using NG_bear.core.Inventory;
using NG_bear.core.Logging;
using OpenCvSharp;
using System;
using System.IO;
using Xunit;

namespace NG_bear.Tests
{
    public class ChestDebugExporterTests : IDisposable
    {
        private readonly string _dir;

        public ChestDebugExporterTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "ng_bear_debug_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { /* 忽略 */ }
        }

        [Fact]
        public void Export_WritesStitchedPreviewAndLatestFrame()
        {
            var log = new ExporterTestLog();
            var exporter = new ChestStitchDebugExporter(_dir, log);

            using var image = new Mat(80, 80, MatType.CV_8UC3, new Scalar(10, 120, 220));
            using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(30, 30, 30));
            var snapshot = new ChestStitchedSnapshot
            {
                Cells = new[]
                {
                    new ChestStitchedCell { Row = 0, Col = 0, Image = image },
                    new ChestStitchedCell { Row = 7, Col = 1, Image = image },
                },
                IsFullGrid = true,
                HasAnyCell = true,
            };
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
                        ReplaceRows = true,
                        IsFullGrid = true,
                        Cells = new[]
                        {
                            new InventoryCellResult
                            {
                                Row = 0, Col = 0, Status = InventoryCellStatus.Ok,
                                Name = "iron_ingot", CanonicalName = "iron_ingot", Quantity = 99,
                            },
                        },
                    },
                },
            };

            string? path = exporter.Export(snapshot, result, frame, 3, 7);

            Assert.NotNull(path);
            Assert.True(File.Exists(path));
            Assert.True(File.Exists(Path.Combine(_dir, "chest_stitch", "latest_stitched.png")));
            Assert.True(File.Exists(Path.Combine(_dir, "chest_stitch", "latest_frame.png")));

            using Mat preview = Cv2.ImRead(path!);
            Assert.False(preview.Empty());
            // 4 列 × 8 行布局（含标题和每格信息区）
            Assert.True(preview.Width > 4 * 96);
            Assert.True(preview.Height > 8 * 96);
            Assert.Contains(log.Entries, e => e.Contains("已导出储物箱拼接图"));
        }

        private sealed class ExporterTestLog : ILogService
        {
            public System.Collections.Generic.List<string> Entries { get; } = new();
            public System.Collections.ObjectModel.ObservableCollection<LogEntry> Logs { get; } = new();
            public event Action? LogAdded { add { } remove { } }

            public void Log(NG_bear.core.Logging.LogLevel level, string module, string message) => Entries.Add($"{module}: {message}");
            public void Info(string module, string message) => Entries.Add($"{module}: {message}");
            public void Action(string module, string message) => Entries.Add($"{module}: {message}");
            public void Warning(string module, string message) => Entries.Add($"{module}: {message}");
            public void Error(string module, string message) => Entries.Add($"{module}: {message}");
            public void Detail(string module, string message) => Entries.Add($"{module}: {message}");
        }
    }
}
