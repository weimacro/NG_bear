using NG_bear.core.Vision;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NG_bear.core.Inventory
{
    /// <summary>
    /// 背包 / 储物箱界面检测与网格扫描。
    ///
    /// 布局坐标全部是参考画面（1904×1067 客户区）下的标定值，运行时按 ViewportMetrics.PrimaryScale 缩放；
    /// 单格裁剪后统一归一到参考格尺寸再交给图集匹配与数量 OCR，因此非参考分辨率也能直接用同一套标定。
    ///
    /// 布局（来自原型 scan_new_chests.py / inventory_scan.py）：
    ///   · 我的背包（独立窗口）：9 列 × 4 行，起点 (502,313)，步距 93，格 86，图标 63；
    ///   · 精灵背包（容器左侧）：5 列 × 4 行，起点 (486,342)，步距 90，格 82，图标 61 —— 仅用于检测容器界面是否打开，不参与物品识别；
    ///   · 储物箱（容器右侧，可滚动）：4 列，起点 (976,350)，步距 88，格 80，图标 59，行起点用水平亮线检测；仓库识别只扫描它。
    /// </summary>
    public sealed class InventoryScanner
    {
        public const string GridBagId = "bag";
        public const string GridChestLeftId = "chest_left";
        public const string GridChestRightId = "chest_right";

        private sealed class GridSpec
        {
            public string Id = "";
            public string Label = "";
            public string SourceKey = "";
            public string SourceLabel = "";
            public int Gx, Gy, Pitch, Cell, Cols, Rows, TileSize, OffsetX, OffsetY;
            public bool FixedRows;
            /// <summary>可滚动网格的行检测纵向范围（参考坐标，闭开区间）。</summary>
            public int DetectYStart, DetectYEnd;
            /// <summary>面板检测：整行边框亮像素占比阈值。</summary>
            public float ProbeLineRatio;
        }

        private static readonly GridSpec BagGrid = new()
        {
            Id = GridBagId,
            Label = "我的背包",
            SourceKey = InventoryLedger.BagSource,
            SourceLabel = "背包",
            Gx = 502, Gy = 313, Pitch = 93, Cell = 86, Cols = 9, Rows = 4,
            // 居中偏移 (86-63)/2 = 11.5：原型在 11/12 四个组合里取最优，实测所有有图标的格子都是 (12,12)
            TileSize = 63, OffsetX = 12, OffsetY = 12,
            FixedRows = true,
            ProbeLineRatio = 0.72f,
        };

        private static readonly GridSpec ChestLeftGrid = new()
        {
            Id = GridChestLeftId,
            Label = "精灵背包",
            SourceKey = InventoryLedger.BagSource,
            SourceLabel = "背包",
            Gx = 486, Gy = 342, Pitch = 90, Cell = 82, Cols = 5, Rows = 4,
            TileSize = 61, OffsetX = 11, OffsetY = 11,
            FixedRows = true,
            ProbeLineRatio = 0.75f,
        };

        private static readonly GridSpec ChestRightGrid = new()
        {
            Id = GridChestRightId,
            Label = "储物箱",
            SourceKey = InventoryLedger.ChestSource,
            SourceLabel = "储物箱",
            Gx = 976, Gy = 350, Pitch = 88, Cell = 80, Cols = 4, Rows = 4,
            TileSize = 59, OffsetX = 11, OffsetY = 11,
            FixedRows = false,
            DetectYStart = 300,
            DetectYEnd = 770,
        };

        private readonly InventoryAtlas _atlas;
        private readonly InventoryQuantityReader _quantity;

        public InventoryScanner(InventoryAtlas atlas, InventoryQuantityReader quantity)
        {
            _atlas = atlas;
            _quantity = quantity;
        }

        // ===== 界面检测 =====

        /// <summary>
        /// 轻量界面检测（每次轮询只做细条灰度统计，不打模板）：
        /// 先看容器左侧「精灵背包」4 行边框是否齐全，再看「我的背包」4 行边框是否至少 3 行成立。
        /// </summary>
        public InventoryPanelKind DetectPanel(Mat frame)
        {
            if (frame == null || frame.Empty()) return InventoryPanelKind.None;

            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;

            if (CountValidFixedRows(frame, ChestLeftGrid, scale) >= ChestLeftGrid.Rows)
                return InventoryPanelKind.Chest;

            if (CountValidFixedRows(frame, BagGrid, scale) >= 3)
                return InventoryPanelKind.Bag;

            return InventoryPanelKind.None;
        }

        /// <summary>
        /// 检测「拿取/放入物品」的数量输入弹窗：弹窗是大块深灰面板 (82,83,81) + 橙色确认按钮 (255,175,97)。
        /// 只在背包/储物箱界面打开时调用；用于暂停识别，避免把弹窗遮挡、选中高亮和中间状态识别进库存日志。
        /// </summary>
        public bool DetectItemInteraction(Mat frame)
        {
            if (frame == null || frame.Empty()) return false;

            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;
            int x0 = Math.Clamp((int)Math.Round(420 * scale), 0, frame.Cols);
            int x1 = Math.Clamp((int)Math.Round(1600 * scale), 0, frame.Cols);
            int y0 = Math.Clamp((int)Math.Round(230 * scale), 0, frame.Rows);
            int y1 = Math.Clamp((int)Math.Round(920 * scale), 0, frame.Rows);
            if (x1 - x0 < 32 || y1 - y0 < 32) return false;

            Mat? copy = null;
            try
            {
                using var roi = new Mat(frame, new Rect(x0, y0, x1 - x0, y1 - y0));
                Mat work = roi;
                if (!roi.IsContinuous())
                {
                    copy = roi.Clone();
                    work = copy;
                }

                int channels = work.Channels();
                if (channels < 3) return false;
                int stride = (int)work.Step();
                var buf = new byte[stride * work.Rows];
                Marshal.Copy(work.Data, buf, 0, buf.Length);

                int step = Math.Max(1, (int)Math.Round(2 * scale));
                int panel = 0;
                int orange = 0;
                int total = 0;
                for (int y = 0; y < work.Rows; y += step)
                {
                    int rowOff = y * stride;
                    for (int x = 0; x < work.Cols; x += step)
                    {
                        int idx = rowOff + x * channels;
                        int b = buf[idx];
                        int g = buf[idx + 1];
                        int r = buf[idx + 2];
                        total++;
                        if (Math.Abs(r - 82) <= 6 && Math.Abs(g - 83) <= 6 && Math.Abs(b - 81) <= 6)
                            panel++;
                        if (r >= 240 && g >= 160 && g <= 195 && b >= 75 && b <= 120)
                            orange++;
                    }
                }

                if (total <= 0) return false;
                return panel >= total * 0.04 && orange >= total * 0.002;
            }
            catch
            {
                return false;
            }
            finally
            {
                copy?.Dispose();
            }
        }

        /// <summary>某一固定的多行网格当前有几行满足「上下边框亮线齐全」。</summary>
        private static int CountValidFixedRows(Mat frame, GridSpec g, double scale)
        {
            int valid = 0;
            int cellS = (int)Math.Round(g.Cell * scale);
            for (int r = 0; r < g.Rows; r++)
            {
                int top = (int)Math.Round((g.Gy + r * g.Pitch) * scale);
                int bottom = top + Math.Max(1, cellS - 1);
                float topRatio = LineBrightRatio(frame, g, scale, top);
                if (topRatio < g.ProbeLineRatio) continue;
                float bottomRatio = LineBrightRatio(frame, g, scale, bottom);
                if (bottomRatio >= g.ProbeLineRatio) valid++;
            }
            return valid;
        }

        /// <summary>参考行位置 y（可带 ±2px 容差）上亮像素（灰度&gt;78）的占比最大值。</summary>
        private static float LineBrightRatio(Mat frame, GridSpec g, double scale, int y)
        {
            int x0 = (int)Math.Round((g.Gx + 9) * scale);
            int x1 = (int)Math.Round((g.Gx + g.Cols * g.Pitch - 10) * scale);
            x0 = Math.Clamp(x0, 0, frame.Cols);
            x1 = Math.Clamp(x1, 0, frame.Cols);
            int width = x1 - x0;
            if (width < 32) return 0f;

            int tol = Math.Max(1, (int)Math.Round(2 * scale));
            int y0 = Math.Clamp(y - tol, 0, frame.Rows);
            int y1 = Math.Clamp(y + tol + 1, 0, frame.Rows);
            int height = y1 - y0;
            if (height <= 0) return 0f;

            using var strip = new Mat(frame, new Rect(x0, y0, width, height));
            using var gray = new Mat();
            Cv2.CvtColor(strip, gray, ColorConversionCodes.BGR2GRAY);

            var buf = new byte[width * height];
            Marshal.Copy(gray.Data, buf, 0, buf.Length);

            float best = 0f;
            for (int row = 0; row < height; row++)
            {
                int sum = 0;
                int off = row * width;
                for (int x = 0; x < width; x++)
                {
                    if (buf[off + x] > 78) sum++;
                }
                float ratio = (float)sum / width;
                if (ratio > best) best = ratio;
            }
            return best;
        }

        /// <summary>按钮浮窗的锚点：返回参考坐标下「面板右边界 / 面板上边界」，由 UI 层换算到屏幕像素。</summary>
        public static (int Right, int Top) GetPanelAnchorRef(InventoryPanelKind panel)
        {
            GridSpec g = panel == InventoryPanelKind.Chest ? ChestRightGrid : BagGrid;
            int right = g.Gx + (g.Cols - 1) * g.Pitch + g.Cell;
            return (right, g.Gy);
        }

        /// <summary>当前帧尺度下按钮浮窗锚点（客户区像素）。</summary>
        public static (int Right, int Top) GetPanelAnchor(InventoryPanelKind panel, Mat frame)
        {
            if (frame == null || frame.Empty()) return (0, 0);
            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;
            (int right, int top) = GetPanelAnchorRef(panel);
            return ((int)Math.Round(right * scale), (int)Math.Round(top * scale));
        }

        // ===== 画面变化签名（自动识别用） =====

        private const int SignatureCols = 32;
        private const int SignatureRows = 16;
        private const int SignaturePixelDelta = 16;

        /// <summary>
        /// 面板区域的低分辨率亮度签名（32×16 个采样点）：自动识别用它判断内容是否变化（滚动 / 物品变动）。
        /// 只做稀疏像素采样，单次开销远小于 1ms。
        /// </summary>
        public byte[] ComputeSignature(Mat frame, InventoryPanelKind panel)
        {
            var signature = new byte[SignatureCols * SignatureRows];
            if (frame == null || frame.Empty() || panel == InventoryPanelKind.None) return signature;

            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;
            double rx0, ry0, rx1, ry1;
            if (panel == InventoryPanelKind.Bag)
            {
                rx0 = BagGrid.Gx;
                ry0 = BagGrid.Gy;
                rx1 = BagGrid.Gx + BagGrid.Cols * BagGrid.Pitch;
                ry1 = BagGrid.Gy + BagGrid.Rows * BagGrid.Pitch;
            }
            else
            {
                // 储物箱签名只看右侧箱子区域（左侧精灵背包内容变化不触发仓库重扫）
                rx0 = ChestRightGrid.Gx;
                ry0 = ChestRightGrid.Gy;
                rx1 = ChestRightGrid.Gx + ChestRightGrid.Cols * ChestRightGrid.Pitch;
                ry1 = ChestRightGrid.Gy + ChestRightGrid.Rows * ChestRightGrid.Pitch;
            }

            int x0 = Math.Clamp((int)Math.Round(rx0 * scale), 0, Math.Max(0, frame.Cols - 1));
            int y0 = Math.Clamp((int)Math.Round(ry0 * scale), 0, Math.Max(0, frame.Rows - 1));
            int x1 = Math.Clamp((int)Math.Round(rx1 * scale), x0 + 1, frame.Cols);
            int y1 = Math.Clamp((int)Math.Round(ry1 * scale), y0 + 1, frame.Rows);
            int spanX = Math.Max(1, x1 - x0);
            int spanY = Math.Max(1, y1 - y0);

            if (!frame.IsContinuous())
            {
                using Mat copy = frame.Clone();
                return ComputeSignature(copy, panel);
            }

            int channels;
            MatType type = frame.Type();
            if (type == MatType.CV_8UC3) channels = 3;
            else if (type == MatType.CV_8UC4) channels = 4;
            else if (type == MatType.CV_8UC1) channels = 1;
            else
            {
                using var converted = new Mat();
                frame.ConvertTo(converted, MatType.CV_8UC3);
                return ComputeSignature(converted, panel);
            }

            IntPtr data = frame.Data;
            int step = (int)frame.Step();
            for (int r = 0; r < SignatureRows; r++)
            {
                int y = y0 + (int)((long)spanY * (2 * r + 1) / (2 * SignatureRows));
                if (y >= frame.Rows) y = frame.Rows - 1;
                for (int c = 0; c < SignatureCols; c++)
                {
                    int x = x0 + (int)((long)spanX * (2 * c + 1) / (2 * SignatureCols));
                    if (x >= frame.Cols) x = frame.Cols - 1;
                    int offset = y * step + x * channels;
                    byte gray;
                    if (channels == 1)
                    {
                        gray = Marshal.ReadByte(data, offset);
                    }
                    else
                    {
                        int b = Marshal.ReadByte(data, offset);
                        int g = Marshal.ReadByte(data, offset + 1);
                        int rr = Marshal.ReadByte(data, offset + 2);
                        gray = (byte)((b * 114 + g * 587 + rr * 299) / 1000);
                    }
                    signature[r * SignatureCols + c] = gray;
                }
            }
            return signature;
        }

        /// <summary>两份签名里亮度变化超过阈值的采样点占比（0~1）；任一份缺失按 1 处理（视为已变化）。</summary>
        public static double SignatureChangeRatio(byte[]? previous, byte[]? current)
        {
            if (previous == null || current == null || previous.Length == 0 || previous.Length != current.Length)
                return 1.0;

            int changed = 0;
            for (int i = 0; i < previous.Length; i++)
            {
                if (Math.Abs(previous[i] - current[i]) > SignaturePixelDelta) changed++;
            }
            return (double)changed / previous.Length;
        }

        // ===== 扫描 =====

        /// <summary>按当前画面与检测到的界面类型执行一次完整识别。</summary>
        public InventoryScanResult Scan(Mat frame, InventoryPanelKind panel)
        {
            if (frame == null || frame.Empty())
                throw new ArgumentException("画面为空", nameof(frame));
            if (!_atlas.IsLoaded)
                throw new InvalidOperationException("物品图集尚未加载完成");

            var sw = Stopwatch.StartNew();
            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;
            var grids = new List<InventoryGridScan>();

            if (panel == InventoryPanelKind.Bag)
            {
                grids.Add(ScanGrid(frame, BagGrid, scale, FixedRowTops(BagGrid, scale)));
            }
            else if (panel == InventoryPanelKind.Chest)
            {
                // 仓库识别：只扫描右侧储物箱；左侧「精灵背包」属于玩家背包，不参与仓库识别
                List<int> rightRows = DetectScrollRows(frame, ChestRightGrid, scale);
                if (rightRows.Count > 0)
                    grids.Add(ScanGrid(frame, ChestRightGrid, scale, rightRows));
            }

            int unknown = 0;
            int covered = 0;
            foreach (InventoryGridScan grid in grids)
            {
                foreach (InventoryCellResult cell in grid.Cells)
                {
                    if (cell.Status == InventoryCellStatus.Unknown || cell.QuantityUnsure) unknown++;
                    else if (cell.Status == InventoryCellStatus.Covered) covered++;
                }
            }

            sw.Stop();
            return new InventoryScanResult
            {
                Panel = panel,
                ScannedAt = DateTime.Now,
                Grids = grids,
                UnknownCells = unknown,
                CoveredCells = covered,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
            };
        }

        private static List<int> FixedRowTops(GridSpec g, double scale)
        {
            var rows = new List<int>(g.Rows);
            for (int r = 0; r < g.Rows; r++)
                rows.Add((int)Math.Round((g.Gy + r * g.Pitch) * scale));
            return rows;
        }

        /// <summary>
        /// 可滚动网格（储物箱）的行起点检测：区域里灰度&gt;78 的整行亮线，
        /// 取「顶边线 + 底边线（相距 cell-1）」成对的候选，再取间距约等于 pitch 的最长等差链。
        /// 与原型 detect_full_rows 一致。
        /// </summary>
        private static List<int> DetectScrollRows(Mat frame, GridSpec g, double scale)
        {
            var result = new List<int>();
            int x0 = (int)Math.Round((g.Gx + 9) * scale);
            int x1 = (int)Math.Round((g.Gx + g.Cols * g.Pitch - 10) * scale);
            int y0 = (int)Math.Round(g.DetectYStart * scale);
            int y1 = (int)Math.Round(g.DetectYEnd * scale);

            x0 = Math.Clamp(x0, 0, frame.Cols);
            x1 = Math.Clamp(x1, 0, frame.Cols);
            y0 = Math.Clamp(y0, 0, frame.Rows);
            y1 = Math.Clamp(y1, 0, frame.Rows);
            int width = x1 - x0;
            int height = y1 - y0;
            if (width < 32 || height < 32) return result;

            using var region = new Mat(frame, new Rect(x0, y0, width, height));
            using var gray = new Mat();
            Cv2.CvtColor(region, gray, ColorConversionCodes.BGR2GRAY);

            var buf = new byte[width * height];
            Marshal.Copy(gray.Data, buf, 0, buf.Length);

            int countThreshold = Math.Max(20, (int)Math.Round(120 * scale));
            var lines = new List<double>();
            double curSum = 0;
            int curCount = 0;
            int curLast = -100;

            for (int row = 0; row < height; row++)
            {
                int off = row * width;
                int sum = 0;
                for (int x = 0; x < width; x++)
                {
                    if (buf[off + x] > 78) sum++;
                }

                if (sum <= countThreshold) continue;

                int y = y0 + row;
                if (curCount > 0 && y - curLast <= 2)
                {
                    curSum += y;
                    curCount++;
                    curLast = y;
                }
                else
                {
                    if (curCount > 0) lines.Add(curSum / curCount);
                    curSum = y;
                    curCount = 1;
                    curLast = y;
                }
            }
            if (curCount > 0) lines.Add(curSum / curCount);
            if (lines.Count < 2) return result;

            int cellS = (int)Math.Round(g.Cell * scale);
            double pitchS = g.Pitch * scale;
            double tolBottom = Math.Max(2, Math.Round(3 * scale));
            double tolPitch = Math.Max(2, Math.Round(2 * scale));

            var tops = new List<int>();
            foreach (double y in lines)
            {
                bool paired = false;
                double bottom = y + Math.Max(1, cellS - 1);
                foreach (double l in lines)
                {
                    if (Math.Abs(l - bottom) <= tolBottom)
                    {
                        paired = true;
                        break;
                    }
                }
                if (paired) tops.Add((int)Math.Round(y));
            }
            tops.Sort();

            // 间距 ≈ pitch 的最长等差链（保持与原型相同的遍历顺序）
            var best = new List<int>();
            for (int i = 0; i < tops.Count; i++)
            {
                var chain = new List<int> { tops[i] };
                for (int j = i + 1; j < tops.Count; j++)
                {
                    if (Math.Abs(tops[j] - chain[chain.Count - 1] - pitchS) <= tolPitch)
                        chain.Add(tops[j]);
                }
                if (chain.Count > best.Count) best = chain;
            }

            return best;
        }

        private InventoryGridScan ScanGrid(Mat frame, GridSpec g, double scale, List<int> rowTops)
        {
            var cells = new List<InventoryCellResult>();
            int cellS = Math.Max(8, (int)Math.Round(g.Cell * scale));

            for (int r = 0; r < rowTops.Count; r++)
            {
                int y0 = rowTops[r];
                for (int c = 0; c < g.Cols; c++)
                {
                    int x0 = (int)Math.Round((g.Gx + c * g.Pitch) * scale);
                    if (x0 < 0 || y0 < 0 || x0 + cellS > frame.Cols || y0 + cellS > frame.Rows)
                    {
                        cells.Add(new InventoryCellResult
                        {
                            Row = r, Col = c, Left = x0, Top = y0, Width = cellS, Height = cellS,
                            Status = InventoryCellStatus.Covered,
                        });
                        continue;
                    }

                    using var crop = new Mat(frame, new Rect(x0, y0, cellS, cellS));
                    // 裁剪视图不是连续内存：先拷成独立的连续 Mat，图集/数量识别里直接按连续缓冲读取像素
                    using Mat cell = cellS == g.Cell
                        ? crop.Clone()
                        : ResizeCell(crop, cellS, g.Cell);

                    InventoryCellMatch match = _atlas.ScanCell(cell, g.TileSize, g.OffsetX, g.OffsetY);

                    int? quantity = null;
                    string quantityText = "";
                    bool unsure = false;
                    string canonical = "";

                    if (match.Status is InventoryCellStatus.Ok or InventoryCellStatus.Alias)
                    {
                        canonical = InventoryCatalog.CanonicalName(match.Name);
                        (quantity, quantityText, unsure) = _quantity.Read(cell);
                    }

                    cells.Add(new InventoryCellResult
                    {
                        Row = r,
                        Col = c,
                        Left = x0,
                        Top = y0,
                        Width = cellS,
                        Height = cellS,
                        Status = match.Status,
                        Name = match.Name,
                        AltName = match.AltName,
                        CanonicalName = canonical,
                        Score = match.Score,
                        Margin = match.Margin,
                        ColorScore = match.ColorScore,
                        ColorMargin = match.ColorMargin,
                        Fallback = match.Fallback,
                        Special = match.Special,
                        Quantity = quantity,
                        QuantityText = quantityText,
                        QuantityUnsure = unsure,
                    });
                }
            }

            return new InventoryGridScan
            {
                GridId = g.Id,
                SourceKey = g.SourceKey,
                SourceLabel = g.SourceLabel,
                Cells = cells,
            };
        }

        // ===== 储物箱整箱拼接（手动滚动时按行拼成 30 格后只识别一次） =====

        public const int ChestColumns = 4;
        public const int ChestMaxRows = 8;
        public const int ChestMaxSlots = 30;

        /// <summary>储物箱最大 30 格 = 前 7 行每行 4 格 + 最后一行 2 格。</summary>
        public static bool IsValidChestSlot(int row, int col)
        {
            if (row < 0 || row >= ChestMaxRows || col < 0 || col >= ChestColumns) return false;
            return row * ChestColumns + col < ChestMaxSlots;
        }

        /// <summary>当前帧尺度下储物箱可见行（行顶边 y，帧像素坐标）。</summary>
        public List<int> DetectChestRowTops(Mat frame)
        {
            if (frame == null || frame.Empty()) return new List<int>();
            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;
            return DetectScrollRows(frame, ChestRightGrid, scale);
        }

        /// <summary>
        /// 抓取当前画面里储物箱的可见行：每行的缩略灰度签名 + 每格归一化到参考尺寸的格子图。
        /// 只做裁剪和缩放，不做物品识别，供 <see cref="ChestGridStitcher"/> 拼接。
        /// </summary>
        public ChestVisibleCapture? CaptureChestVisible(Mat frame)
        {
            if (frame == null || frame.Empty()) return null;
            double scale = ViewportMetrics.FromFrame(frame).PrimaryScale;
            List<int> rowTops = DetectScrollRows(frame, ChestRightGrid, scale);
            if (rowTops.Count == 0) return null;

            int cellS = Math.Max(8, (int)Math.Round(ChestRightGrid.Cell * scale));
            var capture = new ChestVisibleCapture { RowTops = rowTops };

            foreach (int y0 in rowTops)
            {
                capture.RowSignatures.Add(CaptureRowSignature(frame, ChestRightGrid, scale, y0));
                var rowCells = new Mat?[ChestColumns];
                for (int c = 0; c < ChestColumns; c++)
                {
                    int x0 = (int)Math.Round((ChestRightGrid.Gx + c * ChestRightGrid.Pitch) * scale);
                    if (x0 < 0 || y0 < 0 || x0 + cellS > frame.Cols || y0 + cellS > frame.Rows)
                        continue;
                    using var crop = new Mat(frame, new Rect(x0, y0, cellS, cellS));
                    rowCells[c] = cellS == ChestRightGrid.Cell
                        ? crop.Clone()
                        : ResizeCell(crop, cellS, ChestRightGrid.Cell);
                }
                capture.RowCells.Add(rowCells);
            }
            return capture;
        }

        private static byte[] CaptureRowSignature(Mat frame, GridSpec g, double scale, int rowTop)
        {
            int cellS = Math.Max(8, (int)Math.Round(g.Cell * scale));
            int x0 = Math.Clamp((int)Math.Round((g.Gx + 2) * scale), 0, frame.Cols);
            int x1 = Math.Clamp((int)Math.Round((g.Gx + g.Cols * g.Pitch - 2) * scale), x0, frame.Cols);
            int y0 = Math.Clamp(rowTop, 0, frame.Rows);
            int y1 = Math.Clamp(rowTop + cellS, y0, frame.Rows);
            if (x1 - x0 < 4 || y1 - y0 < 4) return new byte[32 * 8];

            using var crop = new Mat(frame, new Rect(x0, y0, x1 - x0, y1 - y0));
            using var gray = new Mat();
            Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
            using var small = new Mat();
            Cv2.Resize(gray, small, new OpenCvSharp.Size(32, 8), 0, 0, InterpolationFlags.Area);
            var sig = new byte[32 * 8];
            Marshal.Copy(small.Data, sig, 0, sig.Length);
            return sig;
        }

        /// <summary>识别拼接好的储物箱格子（Row/Col 为箱内绝对行列，每个格子只识别一次）。</summary>
        public InventoryScanResult ScanStitchedChest(
            IReadOnlyList<ChestStitchedCell> capturedCells,
            bool fullGrid,
            DateTime scannedAt)
        {
            if (!_atlas.IsLoaded)
                throw new InvalidOperationException("物品图集尚未加载完成");

            var sw = Stopwatch.StartNew();
            var cells = new List<InventoryCellResult>();
            var map = new Dictionary<(int Row, int Col), Mat?>();
            foreach (ChestStitchedCell slot in capturedCells)
            {
                if (!IsValidChestSlot(slot.Row, slot.Col)) continue;
                map[(slot.Row, slot.Col)] = slot.Image;
            }

            int maxRows = fullGrid ? ChestMaxRows : 0;
            if (!fullGrid)
            {
                foreach (KeyValuePair<(int Row, int Col), Mat?> pair in map)
                    if (pair.Key.Row + 1 > maxRows) maxRows = pair.Key.Row + 1;
            }

            for (int r = 0; r < maxRows; r++)
            {
                for (int c = 0; c < ChestColumns; c++)
                {
                    if (!IsValidChestSlot(r, c)) continue;
                    if (!map.TryGetValue((r, c), out Mat? cellImage) || cellImage == null || cellImage.Empty())
                    {
                        if (fullGrid || map.ContainsKey((r, c)))
                        {
                            cells.Add(new InventoryCellResult
                            {
                                Row = r,
                                Col = c,
                                Status = InventoryCellStatus.Covered,
                            });
                        }
                        continue;
                    }

                    InventoryCellMatch match = _atlas.ScanCell(cellImage, ChestRightGrid.TileSize,
                        ChestRightGrid.OffsetX, ChestRightGrid.OffsetY);
                    int? quantity = null;
                    string quantityText = "";
                    bool unsure = false;
                    string canonical = "";

                    if (match.Status is InventoryCellStatus.Ok or InventoryCellStatus.Alias)
                    {
                        canonical = InventoryCatalog.CanonicalName(match.Name);
                        (quantity, quantityText, unsure) = _quantity.Read(cellImage);
                    }

                    cells.Add(new InventoryCellResult
                    {
                        Row = r,
                        Col = c,
                        Status = match.Status,
                        Name = match.Name,
                        AltName = match.AltName,
                        CanonicalName = canonical,
                        Score = match.Score,
                        Margin = match.Margin,
                        ColorScore = match.ColorScore,
                        ColorMargin = match.ColorMargin,
                        Fallback = match.Fallback,
                        Special = match.Special,
                        Quantity = quantity,
                        QuantityText = quantityText,
                        QuantityUnsure = unsure,
                    });
                }
            }

            int unknown = 0;
            int covered = 0;
            foreach (InventoryCellResult cell in cells)
            {
                if (cell.Status == InventoryCellStatus.Unknown || cell.QuantityUnsure) unknown++;
                else if (cell.Status == InventoryCellStatus.Covered) covered++;
            }

            sw.Stop();
            return new InventoryScanResult
            {
                Panel = InventoryPanelKind.Chest,
                ScannedAt = scannedAt,
                Grids = new[]
                {
                    new InventoryGridScan
                    {
                        GridId = GridChestRightId,
                        SourceKey = InventoryLedger.ChestSource,
                        SourceLabel = "储物箱",
                        ReplaceRows = true,
                        IsFullGrid = fullGrid,
                        Cells = cells,
                    },
                },
                UnknownCells = unknown,
                CoveredCells = covered,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
            };
        }

        /// <summary>把非参考尺寸的格子裁剪图缩放到参考格尺寸（缩小时用 AREA，放大时用 LINEAR）。</summary>
        private static Mat ResizeCell(Mat crop, int cellS, int cellRef)
        {
            var resized = new Mat();
            Cv2.Resize(crop, resized, new OpenCvSharp.Size(cellRef, cellRef), 0, 0,
                cellS > cellRef ? InterpolationFlags.Area : InterpolationFlags.Linear);
            return resized;
        }
    }
}

