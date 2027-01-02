using NG_bear.core.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NG_bear.core.Inventory
{
    /// <summary>
    /// 物品图集匹配器：把游戏 PC 图标图集（64×64 瓦片拼成的整页 PNG）与背包 / 储物箱格子的截图做匹配。
    ///
    /// 算法与原型完全一致：
    ///   1) 单格质检：前景像素计数判空槽、顶边亮线判遮挡、四角底色判附魔 / 选中特殊格；
    ///   2) 匹配评分：掩码内去均值灰度 NCC 与三通道颜色 NCC 各占一半；
    ///   3) 判定：combined ≥ 0.70 且领先第二名 ≥ 0.025，或颜色分 ≥ 0.55 且颜色领先 ≥ 0.10；
    ///      两个贴图几乎相同（NCC≥0.999）时判别名；非特殊格 combined ≥ 0.55 时采用第一名兜底；
    ///   4) 特殊底色格只用瓦片完全不透明像素重新打分。
    ///
    /// 性能：不做全量精确匹配，先用 16×16 低分辨率描述子（同样按掩码去均值）筛出前 128 名，
    /// 再对候选瓦片按目标尺寸做精确 NCC（与原型的逐格结果一致，实测 252 格仅别名顺序差异）。
    /// 图集只在需要时后台加载，关闭功能后可释放。
    /// </summary>
    public sealed class InventoryAtlas : IDisposable
    {
        // ===== 判定阈值（与原型标定一致）=====
        public const float FgEmpty = 250f;
        public const float LineMin = 95f;
        public const float BgDistSpecial = 40f;
        public const float ThComb = 0.70f;
        public const float ThMargin = 0.025f;
        public const float ThColorScore = 0.55f;
        public const float ThColorMargin = 0.10f;
        public const float ThFallback = 0.55f;
        /// <summary>别名对也要达到兜底相似度才算识别成功：太低分的「巧合同图」按未识别处理。</summary>
        public const float ThAliasMinScore = ThFallback;
        public const float AliasDiff = 0.999f;

        private const int BaseTile = 64;
        private const int BaseTileBytes = BaseTile * BaseTile * 4;
        private const int PageSize = 1024;
        private const int FirstAtlasPage = 3;
        private const int MaxPageTiles = 256;
        private const int Lr = 16;
        private const int LrPixels = Lr * Lr;
        private const int PrefilterTopK = 128;
        private const int SpecialTopN = 30;

        // 图集合成底色与正常槽角底色（BGR，与原型一致）
        private const float ComposeBgB = 47f;
        private const float ComposeBgG = 53f;
        private const float ComposeBgR = 52f;
        private const float NormalBgB = 45f;
        private const float NormalBgG = 47f;
        private const float NormalBgR = 44f;

        private readonly string _assetDir;
        private readonly ILogService _log;
        private readonly object _loadLock = new();
        private readonly object _scanLock = new();
        private readonly object _iconLock = new();
        private readonly Dictionary<int, BitmapSource> _iconCache = new();
        private Task? _loadTask;
        private volatile bool _loaded;
        private volatile bool _disposed;
        private string _loadError = "";

        // ===== 瓦片基础数据（64×64 BGRA，图集原始像素）=====
        private string[] _names = Array.Empty<string>();
        private byte[] _bgra = Array.Empty<byte>();
        private int _count;
        private Dictionary<string, int> _nameToIndex = new(StringComparer.Ordinal);

        // ===== 低分辨率（16×16）掩码内去均值描述子 + 统计量 =====
        private float[] _lrGray = Array.Empty<float>();
        private float[] _lrB = Array.Empty<float>();
        private float[] _lrG = Array.Empty<float>();
        private float[] _lrR = Array.Empty<float>();
        private float[] _lrMask = Array.Empty<float>();
        private float[] _lrN = Array.Empty<float>();
        private float[] _lrGvar = Array.Empty<float>();
        private float[] _lrCvarB = Array.Empty<float>();
        private float[] _lrCvarG = Array.Empty<float>();
        private float[] _lrCvarR = Array.Empty<float>();

        // ===== 扫描用复用缓冲 =====
        private Mat? _tileBase;
        private Mat? _tileScaled;
        private Mat? _patchMat;
        private byte[] _tileScaledBuf = Array.Empty<byte>();
        private float[] _scores = Array.Empty<float>();
        private int[] _orderIndex = Array.Empty<int>();
        private float[] _sortScores = Array.Empty<float>();
        private int[] _sortIndex = Array.Empty<int>();
        private byte[] _patchBuf = Array.Empty<byte>();
        private byte[] _smallBuf = new byte[LrPixels * 3];
        private Mat? _smallMat;
        private Mat? _hsvMat;
        private Mat? _grayMat;

        public InventoryAtlas(string assetDir, ILogService log)
        {
            _assetDir = assetDir;
            _log = log;
        }

        /// <summary>图集是否已加载完成。</summary>
        public bool IsLoaded => _loaded;

        /// <summary>图集加载失败时的错误信息（空字符串表示没有错误）。</summary>
        public string LoadError => _loadError;

        /// <summary>已载入的有效瓦片数量。</summary>
        public int TileCount => _count;

        private string IndexPath => Path.Combine(_assetDir, "index.json");
        private string PagesDir => Path.Combine(_assetDir, "pages");

        /// <summary>
        /// 确保图集已加载（后台线程执行一次）。可重复调用；加载失败时会记录错误并抛出。
        /// </summary>
        public Task EnsureLoadedAsync()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            lock (_loadLock)
            {
                if (_loaded) return Task.CompletedTask;

                if (_loadTask == null || _loadTask.IsFaulted || _loadTask.IsCanceled)
                {
                    _loadError = "";
                    _loadTask = Task.Run(() =>
                    {
                        try
                        {
                            LoadCore();
                        }
                        catch (Exception ex)
                        {
                            _loadError = ex.Message;
                            throw;
                        }
                    });
                }

                return _loadTask;
            }
        }

        /// <summary>释放已加载的图集内存（扫描进行中会拒绝释放，返回 false）。</summary>
        public bool Unload()
        {
            if (!_loaded) return true;

            if (!Monitor.TryEnter(_scanLock))
                return false;

            try
            {
                lock (_loadLock)
                {
                    if (!_loaded) return true;

                    _loaded = false;
                    _loadTask = null;
                    _names = Array.Empty<string>();
                    _bgra = Array.Empty<byte>();
                    _count = 0;
                    _nameToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
                    _lrGray = _lrB = _lrG = _lrR = _lrMask = Array.Empty<float>();
                    _lrN = _lrGvar = _lrCvarB = _lrCvarG = _lrCvarR = Array.Empty<float>();
                    _scores = Array.Empty<float>();
                    _orderIndex = Array.Empty<int>();
                    _sortScores = Array.Empty<float>();
                    _sortIndex = Array.Empty<int>();
                    _tileScaledBuf = Array.Empty<byte>();
                    _patchBuf = Array.Empty<byte>();
                    _tileBase?.Dispose();
                    _tileBase = null;
                    _tileScaled?.Dispose();
                    _tileScaled = null;
                    _patchMat?.Dispose();
                    _patchMat = null;
                    _smallMat?.Dispose();
                    _smallMat = null;
                    _hsvMat?.Dispose();
                    _hsvMat = null;
                    _grayMat?.Dispose();
                    _grayMat = null;
                    lock (_iconLock)
                        _iconCache.Clear();
                }

                GC.Collect();
                return true;
            }
            finally
            {
                Monitor.Exit(_scanLock);
            }
        }

        private void LoadCore()
        {
            var sw = Stopwatch.StartNew();

            string indexPath = IndexPath;
            if (!File.Exists(indexPath))
                throw new FileNotFoundException($"物品图集索引不存在：{indexPath}");

            AtlasIndex? index = JsonSerializer.Deserialize<AtlasIndex>(
                File.ReadAllText(indexPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (index == null || index.Pages.Length <= FirstAtlasPage)
                throw new InvalidOperationException("物品图集索引内容无效");

            int pageCount = index.Pages.Length;
            int maxTiles = Math.Max(1, (pageCount - FirstAtlasPage) * MaxPageTiles);

            _bgra = new byte[maxTiles * BaseTileBytes];
            _names = new string[maxTiles];
            _lrGray = new float[maxTiles * LrPixels];
            _lrB = new float[maxTiles * LrPixels];
            _lrG = new float[maxTiles * LrPixels];
            _lrR = new float[maxTiles * LrPixels];
            _lrMask = new float[maxTiles * LrPixels];
            _lrN = new float[maxTiles];
            _lrGvar = new float[maxTiles];
            _lrCvarB = new float[maxTiles];
            _lrCvarG = new float[maxTiles];
            _lrCvarR = new float[maxTiles];
            _nameToIndex = new Dictionary<string, int>(StringComparer.Ordinal);

            int count = 0;
            var pageBuf = new byte[PageSize * PageSize * 4];

            for (int pi = FirstAtlasPage; pi < pageCount; pi++)
            {
                string pagePath = Path.Combine(PagesDir, $"page_{pi:00}.png");
                if (!File.Exists(pagePath)) continue;

                using Mat page = Cv2.ImRead(pagePath, ImreadModes.Unchanged);
                if (page.Empty()) continue;
                if (page.Cols != PageSize || page.Rows != PageSize || page.Channels() != 4) continue;

                Marshal.Copy(page.Data, pageBuf, 0, pageBuf.Length);

                string[]? list = pi < index.Lists.Length ? index.Lists[pi] : null;
                if (list == null) continue;

                int tileLimit = Math.Min(MaxPageTiles, list.Length);
                for (int ti = 0; ti < tileLimit; ti++)
                {
                    int tr = ti / 16;
                    int tc = ti % 16;

                    // 先判断这块瓦片是否有效（不透明像素 >= 40）
                    int opaque = 0;
                    for (int y = 0; y < BaseTile; y++)
                    {
                        int srcRow = ((tr * BaseTile + y) * PageSize + tc * BaseTile) * 4;
                        for (int x = 0; x < BaseTile; x++)
                        {
                            if (pageBuf[srcRow + x * 4 + 3] > 24) opaque++;
                        }
                    }
                    if (opaque < 40) continue;

                    int dstOff = count * BaseTileBytes;
                    for (int y = 0; y < BaseTile; y++)
                    {
                        int srcRow = ((tr * BaseTile + y) * PageSize + tc * BaseTile) * 4;
                        Buffer.BlockCopy(pageBuf, srcRow, _bgra, dstOff + y * BaseTile * 4, BaseTile * 4);
                    }

                    BuildLowRes(count, dstOff);

                    string name = list[ti];
                    _names[count] = name;
                    _nameToIndex[name] = count;
                    count++;
                }
            }

            _count = count;
            if (count == 0)
                throw new InvalidOperationException("物品图集未加载到任何有效瓦片");

            _scores = new float[count];
            _orderIndex = new int[count];
            _sortScores = new float[count];
            _sortIndex = new int[count];
            for (int i = 0; i < count; i++) _orderIndex[i] = i;

            _tileBase = new Mat(BaseTile, BaseTile, MatType.CV_8UC4);
            _smallMat = new Mat(Lr, Lr, MatType.CV_8UC3);
            _hsvMat = new Mat();
            _grayMat = new Mat();

            _loaded = true;
            sw.Stop();
            _log.Info("物品识别", $"图集已加载：{count} 个物品图标，耗时 {sw.ElapsedMilliseconds} ms");
        }

        /// <summary>为第 tile 块瓦片计算 16×16 低分辨率描述子（4×4 块平均，与 INTER_AREA 一致）。</summary>
        private void BuildLowRes(int tile, int tileOff)
        {
            Span<float> cb = stackalloc float[LrPixels];
            Span<float> cg = stackalloc float[LrPixels];
            Span<float> cr = stackalloc float[LrPixels];
            Span<float> cy = stackalloc float[LrPixels];
            Span<int> blockMasked = stackalloc int[LrPixels];
            Span<bool> lowMask = stackalloc bool[LrPixels];

            int maskedBlocks = 0;
            for (int by = 0; by < Lr; by++)
            {
                for (int bx = 0; bx < Lr; bx++)
                {
                    float sb = 0, sg = 0, sr = 0;
                    int masked = 0;
                    for (int yy = 0; yy < 4; yy++)
                    {
                        int row = tileOff + (by * 4 + yy) * BaseTile * 4;
                        for (int xx = 0; xx < 4; xx++)
                        {
                            int idx = row + (bx * 4 + xx) * 4;
                            byte a = _bgra[idx + 3];
                            if (a > 24) masked++;
                            float al = a / 255f;
                            float inv = 1f - al;
                            sb += _bgra[idx] * al + ComposeBgB * inv;
                            sg += _bgra[idx + 1] * al + ComposeBgG * inv;
                            sr += _bgra[idx + 2] * al + ComposeBgR * inv;
                        }
                    }

                    int li = by * Lr + bx;
                    cb[li] = sb * (1f / 16f);
                    cg[li] = sg * (1f / 16f);
                    cr[li] = sr * (1f / 16f);
                    cy[li] = 0.114f * cb[li] + 0.587f * cg[li] + 0.299f * cr[li];
                    blockMasked[li] = masked;
                    lowMask[li] = masked >= 9;   // 平均掩码 > 0.5
                    if (lowMask[li]) maskedBlocks++;
                }
            }

            // 极稀疏瓦片：低分辨率掩码全空时退回最近邻采样，保证掩码非空
            if (maskedBlocks == 0)
            {
                for (int by = 0; by < Lr; by++)
                {
                    for (int bx = 0; bx < Lr; bx++)
                    {
                        int idx = tileOff + (by * 4 + 2) * BaseTile * 4 + (bx * 4 + 2) * 4;
                        lowMask[by * Lr + bx] = _bgra[idx + 3] > 24;
                    }
                }
            }

            int n = 0;
            float mB = 0, mG = 0, mR = 0, mY = 0;
            for (int i = 0; i < LrPixels; i++)
            {
                if (!lowMask[i]) continue;
                n++;
                mB += cb[i];
                mG += cg[i];
                mR += cr[i];
                mY += cy[i];
            }

            if (n == 0)
            {
                // 兜底：整块当掩码用（理论上不会走到）
                for (int i = 0; i < LrPixels; i++) lowMask[i] = true;
                n = LrPixels;
                mB = mG = mR = mY = 0;
                for (int i = 0; i < LrPixels; i++)
                {
                    mB += cb[i]; mG += cg[i]; mR += cr[i]; mY += cy[i];
                }
            }

            float invN = 1f / n;
            mB *= invN; mG *= invN; mR *= invN; mY *= invN;

            int off = tile * LrPixels;
            float varY = 0, varB = 0, varG = 0, varR = 0;
            for (int i = 0; i < LrPixels; i++)
            {
                if (!lowMask[i])
                {
                    _lrMask[off + i] = 0f;
                    _lrGray[off + i] = 0f;
                    _lrB[off + i] = 0f;
                    _lrG[off + i] = 0f;
                    _lrR[off + i] = 0f;
                    continue;
                }

                float vy = cy[i] - mY;
                float vb = cb[i] - mB;
                float vg = cg[i] - mG;
                float vr = cr[i] - mR;
                _lrMask[off + i] = 1f;
                _lrGray[off + i] = vy;
                _lrB[off + i] = vb;
                _lrG[off + i] = vg;
                _lrR[off + i] = vr;
                varY += vy * vy;
                varB += vb * vb;
                varG += vg * vg;
                varR += vr * vr;
            }

            _lrN[tile] = n;
            _lrGvar[tile] = MathF.Max(varY, 1f);
            _lrCvarB[tile] = MathF.Max(varB, 1f);
            _lrCvarG[tile] = MathF.Max(varG, 1f);
            _lrCvarR[tile] = MathF.Max(varR, 1f);
        }

        // ===== 查询接口 =====

        public string GetTileName(int tileIndex)
            => tileIndex >= 0 && tileIndex < _count ? _names[tileIndex] : "";

        public int FindTileIndex(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            return _nameToIndex.TryGetValue(name, out int ti) ? ti : -1;
        }

        /// <summary>取瓦片的 64×64 图标（用于物品清单显示）；未加载或越界返回 null。</summary>
        public BitmapSource? GetTileBitmap(int tileIndex)
        {
            if (!_loaded || tileIndex < 0 || tileIndex >= _count) return null;

            lock (_iconLock)
            {
                if (_iconCache.TryGetValue(tileIndex, out BitmapSource? cached))
                    return cached;

                var pixels = new byte[BaseTileBytes];
                Buffer.BlockCopy(_bgra, tileIndex * BaseTileBytes, pixels, 0, BaseTileBytes);
                BitmapSource bitmap = BitmapSource.Create(
                    BaseTile, BaseTile, 96, 96, PixelFormats.Bgra32, null, pixels, BaseTile * 4);
                bitmap.Freeze();
                _iconCache[tileIndex] = bitmap;
                return bitmap;
            }
        }

        // ===== 单格扫描 =====

        /// <summary>
        /// 扫描一个单元格（调用方需先把格子归一化到参考尺寸，例如 86×86）。
        /// tileSize 为图标在参考格内的渲染尺寸（63 / 61 / 59），offset 为图标在格内的居中偏移（通常 11,11）。
        /// </summary>
        public InventoryCellMatch ScanCell(Mat cell, int tileSize, int offsetX, int offsetY)
        {
            if (!_loaded)
                throw new InvalidOperationException("物品图集尚未加载");

            lock (_scanLock)
            {
                int cols = cell.Cols;
                int rows = cell.Rows;

                // 1) 前景像素（HSV 饱和度 / 亮度）：去掉四周 4px
                int fg = CountForeground(cell);

                // 2) 顶边亮线：前 4 行中最亮一行的均值，容忍行起点 ±2px 误差
                float line = TopLineBrightness(cell);

                // 3) 四角底色中位数
                CornerBackground(cell, out float bgB, out float bgG, out float bgR);

                if (line < LineMin)
                    return new InventoryCellMatch { Status = InventoryCellStatus.Covered };
                if (fg < FgEmpty)
                    return new InventoryCellMatch { Status = InventoryCellStatus.Empty };

                float db = bgB - NormalBgB;
                float dg = bgG - NormalBgG;
                float dr = bgR - NormalBgR;
                bool special = MathF.Sqrt(db * db + dg * dg + dr * dr) > BgDistSpecial;

                // 4) 取图标区域 patch（参考尺寸）；偏移是各网格标定好的固定值
                int patchLen = tileSize * tileSize * 3;
                if (_patchBuf.Length < patchLen) _patchBuf = new byte[patchLen];

                int ox = Math.Clamp(offsetX, 0, Math.Max(0, cols - tileSize));
                int oy = Math.Clamp(offsetY, 0, Math.Max(0, rows - tileSize));
                if (tileSize <= 0 || ox + tileSize > cols || oy + tileSize > rows)
                    return new InventoryCellMatch { Status = InventoryCellStatus.Unknown };

                LoadPatch(cell, ox, oy, tileSize);

                // 选中高亮格：底色是亮黄（正常底色是深灰），图标区域里几乎没有与底色明显不同的像素 → 空格；
                // 否则把高亮底色归一化成正常深灰底，让预筛 / 精确匹配按普通格处理
                bool highlightBg = bgR >= 205 && bgG >= 150 && bgG <= 220 && bgB >= 65 && bgB <= 135;
                if (highlightBg)
                {
                    if (CountHighlightForeground(bgB, bgG, bgR, tileSize) < 140)
                        return new InventoryCellMatch { Status = InventoryCellStatus.Empty, Special = true };
                    NormalizeHighlightBackground(bgB, bgG, bgR, tileSize);
                }

                // 5) 低分辨率预筛 → 候选列表
                int candidateCount = ShortlistCandidates(_patchBuf, tileSize, _sortIndex);
                if (candidateCount < 2)
                    return new InventoryCellMatch { Status = InventoryCellStatus.Unknown };

                // 6) 候选精确重算
                Span<float> comb = stackalloc float[candidateCount];
                Span<float> color = stackalloc float[candidateCount];
                for (int i = 0; i < candidateCount; i++)
                {
                    Rescore(_patchBuf, tileSize, _sortIndex[i], out float c, out _, out float nc);
                    comb[i] = c;
                    color[i] = nc;
                }

                // 按 combined 降序（插入排序，候选数固定 128）
                for (int i = 1; i < candidateCount; i++)
                {
                    float kc = comb[i];
                    float kcol = color[i];
                    int ki = _sortIndex[i];
                    int j = i - 1;
                    while (j >= 0 && comb[j] < kc)
                    {
                        comb[j + 1] = comb[j];
                        color[j + 1] = color[j];
                        _sortIndex[j + 1] = _sortIndex[j];
                        j--;
                    }
                    comb[j + 1] = kc;
                    color[j + 1] = kcol;
                    _sortIndex[j + 1] = ki;
                }

                // 7) 判定
                if (special)
                {
                    var rescored = new List<(float Score, int Tile)>(SpecialTopN);
                    int topN = Math.Min(SpecialTopN, candidateCount);
                    for (int i = 0; i < topN; i++)
                    {
                        float? s = StrictScore(_patchBuf, tileSize, _sortIndex[i]);
                        if (s.HasValue) rescored.Add((s.Value, _sortIndex[i]));
                    }

                    if (rescored.Count > 0)
                    {
                        rescored.Sort((a, b) => b.Score.CompareTo(a.Score));
                        float s1 = rescored[0].Score;
                        float s2 = rescored.Count > 1 ? rescored[1].Score : -1f;
                        int t1 = rescored[0].Tile;
                        int t2 = rescored.Count > 1 ? rescored[1].Tile : -1;
                        string nm1 = _names[t1];
                        string nm2 = t2 >= 0 ? _names[t2] : "";
                        float margin = s1 - s2;
                        float colorScore = s1;
                        float colorMargin = s1 - s2;
                        return Decide(special, tileSize, s1, nm1, t1, nm2, t2, margin, colorScore, colorMargin);
                    }

                    // 重算为空：退回 combined 前 4 名
                    float fs1 = comb[0];
                    float fs2 = candidateCount > 1 ? comb[1] : -1f;
                    return Decide(true, tileSize, fs1, _names[_sortIndex[0]], _sortIndex[0],
                        candidateCount > 1 ? _names[_sortIndex[1]] : "", candidateCount > 1 ? _sortIndex[1] : -1,
                        fs1 - fs2, fs1, fs1 - fs2);
                }
                else
                {
                    float s1 = comb[0];
                    float s2 = comb[1];
                    int t1 = _sortIndex[0];
                    int t2 = _sortIndex[1];
                    float colorScore = color[0];
                    float colorMargin = color[0] - color[1];
                    return Decide(false, tileSize, s1, _names[t1], t1, _names[t2], t2, s1 - s2, colorScore, colorMargin);
                }
            }
        }

        /// <summary>把单元格内 (ox,oy) 起 tileSize×tileSize 的图标区域拷进复用缓冲。</summary>
        private void LoadPatch(Mat cell, int ox, int oy, int tileSize)
        {
            using Mat patchView = new Mat(cell, new Rect(ox, oy, tileSize, tileSize));
            CopyMatRows(patchView, _patchBuf, tileSize * tileSize * 3);
        }

        /// <summary>
        /// 居中偏移搜索（与原型非固定偏移路径一致）：off0=(cell-tileSize)/2，
        /// 依次尝试 (off0,off0) (off0+1,off0) (off0,off0+1) (off0+1,off0+1)（外层 oy、内层 ox），
        /// 取 top1 精确分数最高的组合，分数相同保留先试的组合。
        /// 为控制耗时，每个候选偏移只用预筛前 8 名瓦片的精确分数代表 top1（实测判定一致）。
        /// </summary>
        private bool TryFindBestOffset(Mat cell, int tileSize, out int bestOx, out int bestOy)
        {
            int cols = cell.Cols;
            int rows = cell.Rows;
            int off0 = (Math.Min(cols, rows) - tileSize) / 2;
            bestOx = off0;
            bestOy = off0;
            float bestTop = float.NegativeInfinity;
            bool found = false;

            for (int oy = off0; oy <= off0 + 1; oy++)
            {
                for (int ox = off0; ox <= off0 + 1; ox++)
                {
                    if (ox < 0 || oy < 0 || ox + tileSize > cols || oy + tileSize > rows) continue;

                    LoadPatch(cell, ox, oy, tileSize);
                    int k = ShortlistCandidates(_patchBuf, tileSize, _sortIndex);
                    if (k < 2) continue;

                    int m = Math.Min(8, k);
                    float top = float.NegativeInfinity;
                    for (int i = 0; i < m; i++)
                    {
                        Rescore(_patchBuf, tileSize, _sortIndex[i], out float c, out _, out _);
                        if (c > top) top = c;
                    }

                    if (top > bestTop)
                    {
                        bestTop = top;
                        bestOx = ox;
                        bestOy = oy;
                        found = true;
                    }
                }
            }
            return found;
        }

        private InventoryCellMatch Decide(bool special, int tileSize, float s1, string nm1, int t1, string nm2, int t2,
            float margin, float colorScore, float colorMargin)
        {
            if (margin < ThMargin && s1 >= ThAliasMinScore && t1 >= 0 && t2 >= 0 && t1 != t2
                && IsTileAlias(t1, t2, tileSize))
            {
                return new InventoryCellMatch
                {
                    Status = InventoryCellStatus.Alias,
                    Name = $"{nm1} / {nm2}",
                    AltName = "",
                    Score = s1,
                    Margin = margin,
                    Special = special,
                };
            }

            if ((s1 >= ThComb && margin >= ThMargin) || (colorScore >= ThColorScore && colorMargin >= ThColorMargin))
            {
                return new InventoryCellMatch
                {
                    Status = InventoryCellStatus.Ok,
                    Name = nm1,
                    AltName = nm2,
                    Score = s1,
                    Margin = margin,
                    ColorScore = colorScore,
                    ColorMargin = colorMargin,
                    Special = special,
                };
            }

            if (!special && s1 >= ThFallback)
            {
                return new InventoryCellMatch
                {
                    Status = InventoryCellStatus.Ok,
                    Name = nm1,
                    AltName = nm2,
                    Score = s1,
                    Margin = margin,
                    ColorScore = colorScore,
                    ColorMargin = colorMargin,
                    Fallback = true,
                    Special = special,
                };
            }

            return new InventoryCellMatch
            {
                Status = InventoryCellStatus.Unknown,
                Name = "",
                AltName = nm2,
                Score = s1,
                Margin = margin,
                ColorScore = colorScore,
                ColorMargin = colorMargin,
                Special = special,
            };
        }

        /// <summary>选中高亮格：统计图标区域内与亮黄底色差异明显的像素数（用于区分空格 / 有物品）。</summary>
        private int CountHighlightForeground(float bgB, float bgG, float bgR, int tileSize)
        {
            int count = 0;
            int px = tileSize * tileSize;
            for (int i = 0, k = 0; i < px; i++, k += 3)
            {
                float db = MathF.Abs(_patchBuf[k] - bgB);
                float dg = MathF.Abs(_patchBuf[k + 1] - bgG);
                float dr = MathF.Abs(_patchBuf[k + 2] - bgR);
                if (db + dg + dr > 90f) count++;
            }
            return count;
        }

        /// <summary>
        /// 选中高亮格：从图标区域边缘向内做连通填充，把亮黄底色以及「图标边缘与亮黄底色的混色描边」
        /// 统一替换成普通格的深灰底色（BGR 56,53,52），图标主体保持不变，避免描边破坏模板匹配。
        /// </summary>
        private void NormalizeHighlightBackground(float bgB, float bgG, float bgR, int tileSize)
        {
            int px = tileSize * tileSize;
            var visited = new bool[px];
            var stack = new Stack<int>();

            bool IsHighlightFamily(int idx)
            {
                int k = idx * 3;
                int b = _patchBuf[k];
                int g = _patchBuf[k + 1];
                int r = _patchBuf[k + 2];
                return r >= 150 && g >= 100 && b >= 45 && r >= g && g >= b;
            }

            void TrySeed(int idx)
            {
                if (visited[idx] || !IsHighlightFamily(idx)) return;
                visited[idx] = true;
                stack.Push(idx);
            }

            for (int i = 0; i < tileSize; i++)
            {
                TrySeed(i);
                TrySeed((tileSize - 1) * tileSize + i);
                TrySeed(i * tileSize);
                TrySeed(i * tileSize + tileSize - 1);
            }

            while (stack.Count > 0)
            {
                int p = stack.Pop();
                int k = p * 3;
                _patchBuf[k] = 56;
                _patchBuf[k + 1] = 53;
                _patchBuf[k + 2] = 52;

                int x = p % tileSize;
                int y = p / tileSize;
                if (x > 0) TrySeed(p - 1);
                if (x < tileSize - 1) TrySeed(p + 1);
                if (y > 0) TrySeed(p - tileSize);
                if (y < tileSize - 1) TrySeed(p + tileSize);
            }
        }

        private int CountForeground(Mat cell)
        {
            if (_hsvMat == null) _hsvMat = new Mat();
            Cv2.CvtColor(cell, _hsvMat, ColorConversionCodes.BGR2HSV);

            int cols = cell.Cols;
            int rows = cell.Rows;
            int len = cols * rows * 3;
            var buf = new byte[len];
            Marshal.Copy(_hsvMat.Data, buf, 0, len);

            int count = 0;
            for (int y = 4; y < rows - 4; y++)
            {
                int row = y * cols * 3;
                for (int x = 4; x < cols - 4; x++)
                {
                    int i = row + x * 3;
                    if (buf[i + 1] > 45 || buf[i + 2] > 110) count++;
                }
            }
            return count;
        }

        private float TopLineBrightness(Mat cell)
        {
            if (_grayMat == null) _grayMat = new Mat();
            Cv2.CvtColor(cell, _grayMat, ColorConversionCodes.BGR2GRAY);

            int cols = cell.Cols;
            int rows = cell.Rows;
            int len = cols * rows;
            var buf = new byte[len];
            Marshal.Copy(_grayMat.Data, buf, 0, len);

            float best = 0f;
            for (int y = 0; y < 4 && y < rows; y++)
            {
                int row = y * cols;
                int sum = 0;
                int n = 0;
                for (int x = 5; x < cols - 5; x++)
                {
                    sum += buf[row + x];
                    n++;
                }
                if (n > 0)
                {
                    float mean = (float)sum / n;
                    if (mean > best) best = mean;
                }
            }
            return best;
        }

        private static void CornerBackground(Mat cell, out float bgB, out float bgG, out float bgR)
        {
            int cols = cell.Cols;
            int rows = cell.Rows;
            var buf = new byte[cols * rows * 3];
            Marshal.Copy(cell.Data, buf, 0, buf.Length);

            Span<int> xs = stackalloc int[] { 8, 8, cols - 14, cols - 14 };
            Span<int> ys = stackalloc int[] { 8, rows - 14, 8, rows - 14 };
            Span<byte> b = stackalloc byte[144];
            Span<byte> g = stackalloc byte[144];
            Span<byte> r = stackalloc byte[144];
            int n = 0;
            for (int p = 0; p < 4; p++)
            {
                for (int yy = 0; yy < 6; yy++)
                {
                    for (int xx = 0; xx < 6; xx++)
                    {
                        int x = Math.Clamp(xs[p] + xx, 0, cols - 1);
                        int y = Math.Clamp(ys[p] + yy, 0, rows - 1);
                        int i = (y * cols + x) * 3;
                        b[n] = buf[i];
                        g[n] = buf[i + 1];
                        r[n] = buf[i + 2];
                        n++;
                    }
                }
            }

            bgB = Median(b, n);
            bgG = Median(g, n);
            bgR = Median(r, n);
        }

        private static float Median(Span<byte> values, int count)
        {
            values = values.Slice(0, count);
            values.Sort();
            if (count == 0) return 0f;
            if (count % 2 == 1) return values[count / 2];
            return (values[count / 2 - 1] + values[count / 2]) * 0.5f;
        }

        private static void CopyMatRows(Mat mat, byte[] dst, int dstLen)
        {
            int rows = mat.Rows;
            int rowBytes = mat.Cols * mat.Channels();
            long step = mat.Step();
            IntPtr basePtr = mat.Data;
            for (int y = 0; y < rows; y++)
            {
                Marshal.Copy(IntPtr.Add(basePtr, (int)(y * step)), dst, y * rowBytes, rowBytes);
            }
            if (dstLen < rows * rowBytes) throw new InvalidOperationException("缓冲不足");
        }

        // ===== 预筛 =====

        /// <summary>
        /// 用 16×16 低分辨率掩码内去均值 NCC 给全部瓦片打分，取前 K 名写入 order（降序）。
        /// 返回候选数量。
        /// </summary>
        private int ShortlistCandidates(byte[] patch, int tileSize, int[] order)
        {
            if (_smallMat == null) _smallMat = new Mat(Lr, Lr, MatType.CV_8UC3);

            // 把 tileSize×tileSize 的 patch 缩到 16×16（INTER_AREA）
            if (_patchMat == null || _patchMat.Rows != tileSize || _patchMat.Cols != tileSize)
            {
                _patchMat?.Dispose();
                _patchMat = new Mat(tileSize, tileSize, MatType.CV_8UC3);
            }
            Marshal.Copy(patch, 0, _patchMat.Data, tileSize * tileSize * 3);
            Cv2.Resize(_patchMat, _smallMat, new OpenCvSharp.Size(Lr, Lr), 0, 0, InterpolationFlags.Area);

            Marshal.Copy(_smallMat.Data, _smallBuf, 0, LrPixels * 3);

            Span<float> pg = stackalloc float[LrPixels];
            Span<float> pb = stackalloc float[LrPixels];
            Span<float> pgg = stackalloc float[LrPixels];
            Span<float> pr = stackalloc float[LrPixels];
            for (int i = 0; i < LrPixels; i++)
            {
                float b = _smallBuf[i * 3];
                float g = _smallBuf[i * 3 + 1];
                float r = _smallBuf[i * 3 + 2];
                pb[i] = b;
                pgg[i] = g;
                pr[i] = r;
                pg[i] = 0.114f * b + 0.587f * g + 0.299f * r;
            }

            var pg2 = new float[LrPixels];
            var pb2 = new float[LrPixels];
            var pgg2 = new float[LrPixels];
            var pr2 = new float[LrPixels];
            for (int i = 0; i < LrPixels; i++)
            {
                pg2[i] = pg[i] * pg[i];
                pb2[i] = pb[i] * pb[i];
                pgg2[i] = pgg[i] * pgg[i];
                pr2[i] = pr[i] * pr[i];
            }

            float[] pgArr = pg.ToArray();
            float[] pbArr = pb.ToArray();
            float[] pggArr = pgg.ToArray();
            float[] prArr = pr.ToArray();

            int count = _count;
            float[] scores = _scores;
            for (int t = 0; t < count; t++)
            {
                int off = t * LrPixels;
                float n = _lrN[t];
                if (n < 1f)
                {
                    scores[t] = -1f;
                    continue;
                }

                float ng = NormCorr(Dot(_lrGray, off, pgArr), Dot(_lrMask, off, pgArr), Dot(_lrMask, off, pg2),
                    n, _lrGvar[t]);
                float cb = NormCorr(Dot(_lrB, off, pbArr), Dot(_lrMask, off, pbArr), Dot(_lrMask, off, pb2),
                    n, _lrCvarB[t]);
                float cg = NormCorr(Dot(_lrG, off, pggArr), Dot(_lrMask, off, pggArr), Dot(_lrMask, off, pgg2),
                    n, _lrCvarG[t]);
                float cr = NormCorr(Dot(_lrR, off, prArr), Dot(_lrMask, off, prArr), Dot(_lrMask, off, pr2),
                    n, _lrCvarR[t]);

                scores[t] = 0.5f * ng + 0.5f * ((cb + cg + cr) / 3f);
            }

            int k = Math.Min(PrefilterTopK, count);
            Array.Copy(scores, _sortScores, count);
            Array.Copy(_orderIndex, _sortIndex, count);
            Array.Sort(_sortScores, _sortIndex, 0, count);

            // Array.Sort 升序：把最大的 k 个挪到 order[0..k)（降序）
            int start = count - k;
            for (int i = 0; i < k; i++)
                order[i] = _sortIndex[count - 1 - i];
            return k;
        }

        private static float NormCorr(float dot, float s1, float s2, float n, float tileVar)
        {
            float va = MathF.Max(s2 - s1 * s1 / n, 1e-3f);
            float denom = MathF.Sqrt(va * tileVar);
            if (denom < 1e-9f) return 0f;
            return Math.Clamp(dot / denom, -1f, 1f);
        }

        private static float Dot(float[] a, int aOffset, float[] b)
        {
            int n = LrPixels;
            int i = 0;
            Vector<float> acc = Vector<float>.Zero;
            int vc = Vector<float>.Count;
            for (; i <= n - vc; i += vc)
            {
                var va = new Vector<float>(a, aOffset + i);
                var vb = new Vector<float>(b, i);
                acc += va * vb;
            }
            float sum = Vector.Dot(acc, Vector<float>.One);
            for (; i < n; i++) sum += a[aOffset + i] * b[i];
            return sum;
        }

        // ===== 精确重算 =====

        /// <summary>把第 tile 块瓦片缩放到 tileSize×tileSize（INTER_AREA），结果放在 _tileScaledBuf（BGRA）。</summary>
        private void LoadScaledTile(int tile, int tileSize)
        {
            if (_tileBase == null) _tileBase = new Mat(BaseTile, BaseTile, MatType.CV_8UC4);
            int need = tileSize * tileSize * 4;
            if (_tileScaledBuf.Length < need) _tileScaledBuf = new byte[need];

            Marshal.Copy(_bgra, tile * BaseTileBytes, _tileBase.Data, BaseTileBytes);

            if (_tileScaled == null || _tileScaled.Rows != tileSize || _tileScaled.Cols != tileSize)
            {
                _tileScaled?.Dispose();
                _tileScaled = new Mat(tileSize, tileSize, MatType.CV_8UC4);
            }

            Cv2.Resize(_tileBase, _tileScaled, new OpenCvSharp.Size(tileSize, tileSize), 0, 0, InterpolationFlags.Area);
            Marshal.Copy(_tileScaled.Data, _tileScaledBuf, 0, need);
        }

        /// <summary>与原型 ncc_vectors 一致：掩码内去均值灰度 NCC 与三通道颜色 NCC。</summary>
        private void Rescore(byte[] patch, int tileSize, int tile, out float combined, out float nccGray, out float nccColor)
        {
            LoadScaledTile(tile, tileSize);
            byte[] tb = _tileScaledBuf;

            double n = 0;
            double tY = 0, tY2 = 0, tB = 0, tB2 = 0, tG = 0, tG2 = 0, tR = 0, tR2 = 0;
            double pY = 0, pY2 = 0, pB = 0, pB2 = 0, pG = 0, pG2 = 0, pR = 0, pR2 = 0;
            double dY = 0, dB = 0, dG = 0, dR = 0;

            int px = tileSize * tileSize;
            for (int i = 0, k4 = 0, k3 = 0; i < px; i++, k4 += 4, k3 += 3)
            {
                byte a = tb[k4 + 3];
                if (a <= 24) continue;

                double al = a / 255.0;
                double inv = 1.0 - al;
                double cb = tb[k4] * al + ComposeBgB * inv;
                double cg = tb[k4 + 1] * al + ComposeBgG * inv;
                double cr = tb[k4 + 2] * al + ComposeBgR * inv;
                double cy = 0.114 * cb + 0.587 * cg + 0.299 * cr;

                double qb = patch[k3];
                double qg = patch[k3 + 1];
                double qr = patch[k3 + 2];
                double qy = 0.114 * qb + 0.587 * qg + 0.299 * qr;

                n++;
                tY += cy; tY2 += cy * cy; tB += cb; tB2 += cb * cb; tG += cg; tG2 += cg * cg; tR += cr; tR2 += cr * cr;
                pY += qy; pY2 += qy * qy; pB += qb; pB2 += qb * qb; pG += qg; pG2 += qg * qg; pR += qr; pR2 += qr * qr;
                dY += cy * qy; dB += cb * qb; dG += cg * qg; dR += cr * qr;
            }

            if (n < 1)
            {
                combined = -1f;
                nccGray = 0f;
                nccColor = 0f;
                return;
            }

            double ng = ChannelNcc(dY, tY, tY2, pY, pY2, n);
            double nb = ChannelNcc(dB, tB, tB2, pB, pB2, n);
            double ngg = ChannelNcc(dG, tG, tG2, pG, pG2, n);
            double nr = ChannelNcc(dR, tR, tR2, pR, pR2, n);

            nccGray = (float)ng;
            nccColor = (float)((nb + ngg + nr) / 3.0);
            combined = (float)(0.5 * ng + 0.5 * nccColor);
        }

        private static double ChannelNcc(double dot, double tSum, double tSum2, double pSum, double pSum2, double n)
        {
            double varT = Math.Max(tSum2 - tSum * tSum / n, 1.0);
            double varP = Math.Max(pSum2 - pSum * pSum / n, 1e-3);
            double cov = dot - tSum * pSum / n;
            double denom = Math.Sqrt(varP * varT);
            if (denom < 1e-9) return 0.0;
            return Math.Clamp(cov / denom, -1.0, 1.0);
        }

        /// <summary>附魔 / 高亮格：只用瓦片完全不透明像素（alpha≥250）重算，与原型 strict_score 一致。</summary>
        private float? StrictScore(byte[] patch, int tileSize, int tile)
        {
            LoadScaledTile(tile, tileSize);
            byte[] tb = _tileScaledBuf;

            int px = tileSize * tileSize;
            int cnt = 0;
            for (int i = 0, k4 = 0; i < px; i++, k4 += 4)
            {
                if (tb[k4 + 3] >= 250) cnt++;
            }
            if (cnt < 40) return null;

            Span<double> sSum = stackalloc double[3];
            Span<double> tSum = stackalloc double[3];
            Span<double> cov = stackalloc double[3];
            Span<double> va = stackalloc double[3];
            Span<double> vb = stackalloc double[3];

            for (int i = 0, k4 = 0, k3 = 0; i < px; i++, k4 += 4, k3 += 3)
            {
                if (tb[k4 + 3] < 250) continue;
                double al = tb[k4 + 3] / 255.0;
                double inv = 1.0 - al;
                double cb = tb[k4] * al + ComposeBgB * inv;
                double cg = tb[k4 + 1] * al + ComposeBgG * inv;
                double cr = tb[k4 + 2] * al + ComposeBgR * inv;
                double qb = patch[k3];
                double qg = patch[k3 + 1];
                double qr = patch[k3 + 2];

                sSum[0] += qb; sSum[1] += qg; sSum[2] += qr;
                tSum[0] += cb; tSum[1] += cg; tSum[2] += cr;
                cov[0] += qb * cb; cov[1] += qg * cg; cov[2] += qr * cr;
                va[0] += qb * qb; va[1] += qg * qg; va[2] += qr * qr;
                vb[0] += cb * cb; vb[1] += cg * cg; vb[2] += cr * cr;
            }

            double gsSum = 0;
            Span<double> gs = stackalloc double[3];
            for (int ch = 0; ch < 3; ch++)
            {
                double s0 = sSum[ch] / cnt;
                double t0 = tSum[ch] / cnt;
                double c = cov[ch] - s0 * tSum[ch] - t0 * sSum[ch] + cnt * s0 * t0;
                double vA = Math.Max(va[ch] - cnt * s0 * s0, 0);
                double vB = Math.Max(vb[ch] - cnt * t0 * t0, 0);
                gs[ch] = c / Math.Sqrt(Math.Max(vA, 1e-6) * Math.Max(vB, 1e-6));
                gsSum += gs[ch];
            }

            double g = 0.114 * gs[0] + 0.587 * gs[1] + 0.299 * gs[2];
            double cMean = gsSum / 3.0;
            return (float)(0.5 * g + 0.5 * cMean);
        }

        /// <summary>两个瓦片是否几乎相同（同图别名），与原型 tile_alias 一致。</summary>
        private bool IsTileAlias(int t1, int t2, int tileSize)
        {
            if (t1 == t2) return true;

            int ts = tileSize > 0 ? tileSize : BaseTile;

            var a = new byte[ts * ts * 4];
            LoadScaledTile(t1, ts);
            Buffer.BlockCopy(_tileScaledBuf, 0, a, 0, a.Length);

            var b = new byte[ts * ts * 4];
            LoadScaledTile(t2, ts);
            Buffer.BlockCopy(_tileScaledBuf, 0, b, 0, b.Length);

            int px = ts * ts;
            int ca = 0, cb = 0;
            for (int i = 0; i < px; i++)
            {
                if (a[i * 4 + 3] >= 250) ca++;
                if (b[i * 4 + 3] >= 250) cb++;
            }
            if (ca != cb) return false;

            var ga = new float[px];
            var gb = new float[px];
            int m = 0;
            for (int i = 0, k = 0; i < px; i++, k += 4)
            {
                if (a[k + 3] < 250 || b[k + 3] < 250) continue;
                double ala = a[k + 3] / 255.0;
                double alb = b[k + 3] / 255.0;
                double ab = a[k] * ala + ComposeBgB * (1 - ala);
                double ag = a[k + 1] * ala + ComposeBgG * (1 - ala);
                double ar = a[k + 2] * ala + ComposeBgR * (1 - ala);
                double bb = b[k] * alb + ComposeBgB * (1 - alb);
                double bg = b[k + 1] * alb + ComposeBgG * (1 - alb);
                double br = b[k + 2] * alb + ComposeBgR * (1 - alb);
                ga[m] = (float)(0.114 * ab + 0.587 * ag + 0.299 * ar);
                gb[m] = (float)(0.114 * bb + 0.587 * bg + 0.299 * br);
                m++;
            }
            if (m < 100) return false;

            double meanA = 0, meanB = 0;
            for (int i = 0; i < m; i++) { meanA += ga[i]; meanB += gb[i]; }
            meanA /= m;
            meanB /= m;

            double dot = 0, na = 0, nb2 = 0;
            for (int i = 0; i < m; i++)
            {
                double va = ga[i] - meanA;
                double vb = gb[i] - meanB;
                dot += va * vb;
                na += va * va;
                nb2 += vb * vb;
            }
            double denom = Math.Sqrt(na) * Math.Sqrt(nb2);
            return denom > 1e-6 && dot / denom >= AliasDiff;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unload();
        }

        private sealed class AtlasIndex
        {
            public string[] Pages { get; set; } = Array.Empty<string>();
            public string[][] Lists { get; set; } = Array.Empty<string[]>();
        }
    }
}

