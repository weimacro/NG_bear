using OpenCvSharp;
using System;
using System.Collections.Generic;

namespace NG_bear.core.Inventory
{
    /// <summary>一帧里储物箱可见行的抓取结果（由 InventoryScanner 生成）。</summary>
    public sealed class ChestVisibleCapture
    {
        public List<int> RowTops { get; set; } = new();
        public List<byte[]> RowSignatures { get; } = new();
        public List<Mat?[]> RowCells { get; } = new();
    }

    /// <summary>拼接网格里的一个格子（Row/Col 为箱内绝对行列，Image 为参考尺寸 80×80）。</summary>
    public sealed class ChestStitchedCell
    {
        public int Row { get; init; }
        public int Col { get; init; }
        public Mat? Image { get; init; }
    }

    /// <summary>一次拼接识别用的快照（格子图已克隆，识别线程可安全使用）。</summary>
    public sealed class ChestStitchedSnapshot
    {
        public IReadOnlyList<ChestStitchedCell> Cells { get; init; } = Array.Empty<ChestStitchedCell>();
        public bool IsFullGrid { get; init; }
        public bool HasAnyCell { get; init; }

        public void DisposeImages()
        {
            foreach (ChestStitchedCell cell in Cells)
            {
                try { cell.Image?.Dispose(); } catch { /* 忽略 */ }
            }
        }
    }

    /// <summary>
    /// 储物箱整箱拼接器：手动滚动箱子时，把每一帧可见行按「行图像相似度」对齐到箱内绝对行号，
    /// 拼成最大 30 格（7×4+2）的完整网格；等停稳或关箱后整箱只识别一次，
    /// 从根上避免逐屏识别 + 行合并造成的重复计数。
    /// </summary>
    public sealed class ChestGridStitcher : IDisposable
    {
        private const int MaxRows = InventoryScanner.ChestMaxRows;
        private const int Cols = InventoryScanner.ChestColumns;
        private const int RowMatchThreshold = 24; // 行缩略图平均灰度差阈值

        private readonly object _sync = new();
        private readonly Mat?[,] _cells = new Mat?[MaxRows, Cols];
        private readonly byte[]?[] _rowSigs = new byte[]?[MaxRows];
        private readonly bool[] _rowCaptured = new bool[MaxRows];
        private List<byte[]> _lastVisibleSigs = new();
        private int _lastStartRow = -1;
        private bool _disposed;

        public void Reset()
        {
            lock (_sync)
            {
                for (int r = 0; r < MaxRows; r++)
                {
                    for (int c = 0; c < Cols; c++)
                    {
                        _cells[r, c]?.Dispose();
                        _cells[r, c] = null;
                    }
                    _rowSigs[r] = null;
                    _rowCaptured[r] = false;
                }
                _lastVisibleSigs = new List<byte[]>();
                _lastStartRow = -1;
            }
        }

        /// <summary>喂入一帧；返回是否合并了新画面（未检测到行时返回 false）。</summary>
        public bool Feed(InventoryScanner scanner, Mat frame)
        {
            ChestVisibleCapture? capture = scanner.CaptureChestVisible(frame);
            if (capture == null) return false;
            return FeedCapture(capture);
        }

        /// <summary>喂入已抓取的可见行（扫描器裁剪结果，测试可直接构造）。</summary>
        public bool FeedCapture(ChestVisibleCapture capture)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    DisposeCapture(capture);
                    return false;
                }

                int visibleCount = capture.RowSignatures.Count;
                if (visibleCount == 0)
                {
                    DisposeCapture(capture);
                    return false;
                }

                int maxStart = Math.Max(0, MaxRows - visibleCount);
                int startRow = DetermineStartRow(capture.RowSignatures, visibleCount, maxStart);
                if (startRow < 0) startRow = 0;
                if (startRow > maxStart) startRow = maxStart;

                for (int j = 0; j < visibleCount; j++)
                {
                    int absRow = startRow + j;
                    if (absRow < 0 || absRow >= MaxRows) continue;

                    for (int c = 0; c < Cols; c++)
                    {
                        Mat? image = capture.RowCells[j][c];
                        if (!InventoryScanner.IsValidChestSlot(absRow, c))
                        {
                            image?.Dispose();
                            capture.RowCells[j][c] = null;
                            continue;
                        }
                        if (image == null) continue;
                        _cells[absRow, c]?.Dispose();
                        _cells[absRow, c] = image;
                        capture.RowCells[j][c] = null;
                    }

                    _rowSigs[absRow] = capture.RowSignatures[j];
                    _rowCaptured[absRow] = true;
                }

                _lastVisibleSigs = new List<byte[]>(capture.RowSignatures);
                _lastStartRow = startRow;
                DisposeCapture(capture);
                return true;
            }
        }

        private int DetermineStartRow(List<byte[]> currentSigs, int visibleCount, int maxStart)
        {
            bool anyCaptured = false;
            for (int r = 0; r < MaxRows; r++)
                if (_rowCaptured[r]) { anyCaptured = true; break; }
            if (!anyCaptured) return 0;

            // 1) 优先和已拼接的绝对行匹配（滚动后直接得到绝对行号）
            int bestStart = -1;
            int bestScore = int.MaxValue;
            int bestMatched = 0;
            for (int s = 0; s <= maxStart; s++)
            {
                int matched = 0;
                long totalDiff = 0;
                for (int j = 0; j < visibleCount; j++)
                {
                    int abs = s + j;
                    if (abs >= MaxRows || !_rowCaptured[abs] || _rowSigs[abs] == null) continue;
                    matched++;
                    totalDiff += SignatureDiff(currentSigs[j], _rowSigs[abs]!);
                }
                if (matched == 0) continue;

                int score = (int)(totalDiff / matched);
                if (score > RowMatchThreshold) continue;

                bool better = bestStart < 0
                    || score < bestScore
                    || (score == bestScore && matched > bestMatched)
                    || (score == bestScore && matched == bestMatched &&
                        Math.Abs(s - _lastStartRow) < Math.Abs(bestStart - _lastStartRow));
                if (better)
                {
                    bestStart = s;
                    bestScore = score;
                    bestMatched = matched;
                }
            }
            if (bestStart >= 0) return bestStart;

            // 2) 和上一帧可见行做位移匹配（新行还没拼进网格时）
            if (_lastStartRow >= 0 && _lastVisibleSigs.Count > 0)
            {
                int prevStart = _lastStartRow;
                int prevCount = _lastVisibleSigs.Count;
                int bestShiftStart = -1;
                int bestShiftScore = int.MaxValue;
                int bestShiftAbs = int.MaxValue;
                for (int shift = -(visibleCount - 1); shift <= visibleCount - 1; shift++)
                {
                    int ns = prevStart + shift;
                    if (ns < 0 || ns > maxStart) continue;
                    int overlap = 0;
                    long totalDiff = 0;
                    for (int j = 0; j < visibleCount; j++)
                    {
                        int abs = ns + j;
                        int pi = abs - prevStart;
                        if (pi < 0 || pi >= prevCount) continue;
                        overlap++;
                        totalDiff += SignatureDiff(currentSigs[j], _lastVisibleSigs[pi]);
                    }
                    if (overlap == 0) continue;
                    int score = (int)(totalDiff / overlap);
                    if (score > RowMatchThreshold) continue;

                    int absShift = Math.Abs(shift);
                    if (bestShiftStart < 0 || score < bestShiftScore ||
                        (score == bestShiftScore && absShift < bestShiftAbs))
                    {
                        bestShiftStart = ns;
                        bestShiftScore = score;
                        bestShiftAbs = absShift;
                    }
                }
                if (bestShiftStart >= 0) return bestShiftStart;
            }

            // 3) 兜底：按向下翻了一屏处理
            return _lastStartRow >= 0 ? Math.Min(_lastStartRow + visibleCount, maxStart) : 0;
        }

        public bool IsFullGrid
        {
            get
            {
                lock (_sync)
                {
                    for (int r = 0; r < MaxRows; r++)
                        if (!_rowCaptured[r]) return false;
                    return true;
                }
            }
        }

        public bool HasAnyCell
        {
            get
            {
                lock (_sync)
                {
                    for (int r = 0; r < MaxRows; r++)
                        if (_rowCaptured[r]) return true;
                    return false;
                }
            }
        }

        /// <summary>克隆当前已拼接的格子，交给后台识别线程使用（调用方负责 DisposeImages）。</summary>
        public ChestStitchedSnapshot SnapshotForRecognition()
        {
            lock (_sync)
            {
                var list = new List<ChestStitchedCell>();
                bool full = true;
                for (int r = 0; r < MaxRows; r++)
                {
                    if (!_rowCaptured[r]) full = false;
                    if (!_rowCaptured[r]) continue;
                    for (int c = 0; c < Cols; c++)
                    {
                        if (!InventoryScanner.IsValidChestSlot(r, c)) continue;
                        Mat? image = _cells[r, c];
                        list.Add(new ChestStitchedCell
                        {
                            Row = r,
                            Col = c,
                            Image = image == null || image.Empty() ? null : image.Clone(),
                        });
                    }
                }

                return new ChestStitchedSnapshot
                {
                    Cells = list,
                    IsFullGrid = full && list.Count > 0,
                    HasAnyCell = list.Count > 0,
                };
            }
        }

        private static void DisposeCapture(ChestVisibleCapture capture)
        {
            foreach (Mat?[] row in capture.RowCells)
            {
                foreach (Mat? image in row)
                {
                    try { image?.Dispose(); } catch { /* 忽略 */ }
                }
            }
        }

        private static int SignatureDiff(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length) return int.MaxValue;
            long sum = 0;
            for (int i = 0; i < a.Length; i++)
                sum += Math.Abs(a[i] - b[i]);
            return (int)(sum / a.Length);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                for (int r = 0; r < MaxRows; r++)
                {
                    for (int c = 0; c < Cols; c++)
                    {
                        _cells[r, c]?.Dispose();
                        _cells[r, c] = null;
                    }
                }
            }
        }
    }
}
