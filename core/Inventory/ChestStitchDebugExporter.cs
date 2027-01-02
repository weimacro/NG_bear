using NG_bear.core.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NG_bear.core.Inventory
{
    /// <summary>
    /// 调试模式下的储物箱拼接导出：把拼接好的 4×8（30 有效格）网格渲染成一张带行列编号和识别结果的
    /// 预览图，同时保存触发这次识别的原始帧，输出到 %AppData%\NG_bear\debug\chest_stitch。
    /// </summary>
    public sealed class ChestStitchDebugExporter
    {
        private const int CellSize = 96;
        private const int InfoHeight = 30;
        private const int Pad = 4;
        private const int HeaderHeight = 26;
        private const int KeepFiles = 40;

        private readonly string _directory;
        private readonly ILogService _log;
        private readonly object _sync = new();
        private int _sequence;

        public ChestStitchDebugExporter(string debugDirectory, ILogService log)
        {
            _directory = Path.Combine(debugDirectory, "chest_stitch");
            _log = log;
        }

        public string DirectoryPath => _directory;

        /// <summary>导出拼接预览图 + 当前帧；返回拼接图路径（失败返回 null）。</summary>
        public string? Export(ChestStitchedSnapshot snapshot, InventoryScanResult result, Mat? frame, int chestId, int sessionId)
        {
            if (snapshot == null || result == null) return null;

            lock (_sync)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(_directory);
                    _sequence++;

                    DateTime now = DateTime.Now;
                    string stamp = now.ToString("yyyyMMdd_HHmmss_fff");
                    string stitchedName = $"stitched_{stamp}.png";
                    string frameName = $"frame_{stamp}.png";
                    string stitchedPath = Path.Combine(_directory, stitchedName);
                    string framePath = Path.Combine(_directory, frameName);

                    using (Mat composite = BuildComposite(snapshot, result, chestId, sessionId, now))
                    {
                        if (composite.Empty() || !Cv2.ImWrite(stitchedPath, composite))
                        {
                            _log.Warning("调试", $"导出储物箱拼接图失败：{stitchedPath}");
                            return null;
                        }
                    }

                    TryCopy(stitchedPath, Path.Combine(_directory, "latest_stitched.png"));

                    bool frameSaved = false;
                    if (frame != null && !frame.Empty())
                    {
                        frameSaved = Cv2.ImWrite(framePath, frame);
                        if (frameSaved)
                            TryCopy(framePath, Path.Combine(_directory, "latest_frame.png"));
                    }

                    CleanupOldFiles();

                    int rows = snapshot.Cells.Select(c => c.Row).Distinct().Count();
                    _log.Info("调试",
                        $"已导出储物箱拼接图：{stitchedPath}（箱 #{chestId} 会话 {sessionId}，" +
                        $"格子 {snapshot.Cells.Count}，行 {rows}，整箱={snapshot.IsFullGrid}，" +
                        $"识别 {result.Grids.SelectMany(g => g.Cells).Count(c => c.Status is InventoryCellStatus.Ok or InventoryCellStatus.Alias)} 格" +
                        (frameSaved ? $"，当前帧 {framePath}" : "") + "）");
                    return stitchedPath;
                }
                catch (Exception ex)
                {
                    _log.Warning("调试", $"导出储物箱拼接图异常：{ex.Message}");
                    return null;
                }
            }
        }

        private static Mat BuildComposite(ChestStitchedSnapshot snapshot, InventoryScanResult result,
            int chestId, int sessionId, DateTime time)
        {
            var cellResults = new Dictionary<(int Row, int Col), InventoryCellResult>();
            foreach (InventoryGridScan grid in result.Grids)
            {
                foreach (InventoryCellResult cell in grid.Cells)
                    cellResults[(cell.Row, cell.Col)] = cell;
            }

            var cellImages = new Dictionary<(int Row, int Col), Mat>();
            foreach (ChestStitchedCell cell in snapshot.Cells)
            {
                if (cell.Image != null && !cell.Image.Empty())
                    cellImages[(cell.Row, cell.Col)] = cell.Image;
            }

            int cols = InventoryScanner.ChestColumns;
            int rows = InventoryScanner.ChestMaxRows;
            int blockW = CellSize + Pad;
            int blockH = CellSize + InfoHeight + Pad;
            int width = Pad + cols * blockW;
            int height = HeaderHeight + Pad + rows * blockH;

            var canvas = new Mat(height, width, MatType.CV_8UC3, new Scalar(24, 24, 24));
            Cv2.PutText(canvas,
                $"Chest #{chestId} session {sessionId} full={snapshot.IsFullGrid} cells={snapshot.Cells.Count} {time:HH:mm:ss.fff}",
                new Point(6, 17), HersheyFonts.HersheySimplex, 0.45, new Scalar(230, 230, 230), 1, LineTypes.AntiAlias);

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int x = Pad + c * blockW;
                    int y = HeaderHeight + Pad + r * blockH;
                    bool validSlot = InventoryScanner.IsValidChestSlot(r, c);
                    int slotIndex = r * cols + c + 1;

                    var cellRect = new Rect(x, y, CellSize, CellSize);
                    cellImages.TryGetValue((r, c), out Mat? image);
                    if (!validSlot)
                    {
                        Cv2.Rectangle(canvas, cellRect, new Scalar(70, 70, 70), -1);
                        Cv2.PutText(canvas, "N/A", new Point(x + 28, y + 54),
                            HersheyFonts.HersheySimplex, 0.55, new Scalar(150, 150, 150), 1, LineTypes.AntiAlias);
                    }
                    else if (image == null || image.Empty())
                    {
                        Cv2.Rectangle(canvas, cellRect, new Scalar(55, 55, 80), -1);
                        Cv2.PutText(canvas, "MISSING", new Point(x + 16, y + 54),
                            HersheyFonts.HersheySimplex, 0.45, new Scalar(200, 140, 140), 1, LineTypes.AntiAlias);
                    }
                    else
                    {
                        using var resized = new Mat();
                        Cv2.Resize(image, resized, new Size(CellSize, CellSize), 0, 0, InterpolationFlags.Linear);
                        using var roi = new Mat(canvas, cellRect);
                        resized.CopyTo(roi);
                    }

                    Cv2.Rectangle(canvas, cellRect, validSlot ? new Scalar(190, 190, 190) : new Scalar(90, 90, 90),
                        1, LineTypes.AntiAlias);

                    string label = validSlot ? $"R{r}C{c} #{slotIndex}" : $"R{r}C{c} -";
                    Cv2.PutText(canvas, label, new Point(x + 3, y + CellSize + 11),
                        HersheyFonts.HersheySimplex, 0.36, new Scalar(235, 235, 235), 1, LineTypes.AntiAlias);

                    if (validSlot)
                    {
                        string detail;
                        if (cellResults.TryGetValue((r, c), out InventoryCellResult? cr))
                        {
                            if (cr.Status is InventoryCellStatus.Ok or InventoryCellStatus.Alias)
                            {
                                string name = string.IsNullOrEmpty(cr.Name) ? "?" : cr.Name;
                                if (name.Length > 12) name = name.Substring(0, 12);
                                string qty = cr.Quantity.HasValue ? cr.Quantity.Value.ToString() : "?";
                                detail = $"{name} x{qty}";
                            }
                            else
                            {
                                detail = cr.Status.ToString();
                            }
                        }
                        else
                        {
                            detail = image != null ? "not-scanned" : "";
                        }

                        if (detail.Length > 0)
                        {
                            Cv2.PutText(canvas, detail, new Point(x + 3, y + CellSize + 24),
                                HersheyFonts.HersheySimplex, 0.33, new Scalar(150, 220, 255), 1, LineTypes.AntiAlias);
                        }
                    }
                }
            }

            return canvas;
        }

        private static void TryCopy(string source, string destination)
        {
            try
            {
                File.Copy(source, destination, overwrite: true);
            }
            catch
            {
                // 预览副本失败不影响主导出
            }
        }

        private void CleanupOldFiles()
        {
            try
            {
                var files = new DirectoryInfo(_directory).GetFiles("*.png")
                    .Where(f => f.Name.StartsWith("stitched_", StringComparison.OrdinalIgnoreCase) ||
                                f.Name.StartsWith("frame_", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ToList();
                foreach (FileInfo file in files.Skip(KeepFiles * 2))
                {
                    try { file.Delete(); } catch { /* 忽略清理失败 */ }
                }
            }
            catch
            {
                // 忽略清理失败
            }
        }
    }
}
