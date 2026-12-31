using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace NG_bear.core.Inventory
{
    /// <summary>
    /// 堆叠数量 OCR：在单元格左上角的黄色数字条里提取字形，再与标定好的 0-9 / 收藏星标模板逐像素比对。
    /// 规则与原型一致：
    ///   - 黄色掩码：HSV H∈[12,38]、V&gt;150、S&gt;70，只保留 [5:20, 7:60] 的数字条；
    ///   - 8 邻域连通域，合格字形 8≤高≤12、4≤宽≤9、面积≥12，落进 14×9 画布 (2,1) 起点；
    ///   - 模板相似度取 9 个 ±1 像素位移下的最大值，低于 0.70 判为不确定；
    ///   - 星标（收藏）跳过；没有任何数字时数量按 1 处理。
    /// 输入必须是参考尺寸的单元格截图（与标定字体一致）。
    /// </summary>
    public sealed class InventoryQuantityReader
    {
        private const int CanvasW = 9;
        private const int CanvasH = 14;
        private const int CanvasPixels = CanvasW * CanvasH;

        private static readonly (char Key, byte[] Mask, int Ones)[] Templates;

        static InventoryQuantityReader()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Inventory", "digits.json");
            Templates = LoadTemplatesFromFile(path);
        }

        /// <summary>按文件加载字形模板（默认用随程序发布的 digits.json）。</summary>
        private static (char Key, byte[] Mask, int Ones)[] LoadTemplatesFromFile(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"数量字形模板不存在：{path}");

            Dictionary<string, string[]>? raw = JsonSerializer.Deserialize<Dictionary<string, string[]>>(
                File.ReadAllText(path));
            if (raw == null || raw.Count == 0)
                throw new InvalidOperationException("数量字形模板内容为空");

            var list = new List<(char, byte[], int)>(raw.Count);
            foreach (KeyValuePair<string, string[]> pair in raw)
            {
                if (string.IsNullOrEmpty(pair.Key)) continue;
                var mask = new byte[CanvasPixels];
                int ones = 0;
                for (int y = 0; y < CanvasH && y < pair.Value.Length; y++)
                {
                    string row = pair.Value[y];
                    for (int x = 0; x < CanvasW && x < row.Length; x++)
                    {
                        if (row[x] == '1')
                        {
                            mask[y * CanvasW + x] = 1;
                            ones++;
                        }
                    }
                }
                list.Add((pair.Key[0], mask, ones));
            }
            return list.ToArray();
        }

        /// <summary>
        /// 读取单元格的数量。返回 (数量, 识别字符串, 是否不确定)：
        /// 没有数字时数量为 1；某个字形匹配分数低于 0.70 时数量为 null（不确定）。
        /// </summary>
        public (int? Quantity, string Text, bool Unsure) Read(Mat cell)
        {
            if (cell.Empty() || cell.Channels() != 3)
                return (1, "", false);

            List<byte[]> glyphs = ExtractGlyphs(cell);
            if (glyphs.Count == 0)
                return (1, "", false);

            var sb = new System.Text.StringBuilder();
            foreach (byte[] glyph in glyphs)
            {
                char best = '\0';
                double bestValue = -1;
                foreach ((char key, byte[] mask, int ones) in Templates)
                {
                    double v = Similarity(mask, ones, glyph);
                    if (v > bestValue)
                    {
                        best = key;
                        bestValue = v;
                    }
                }

                if (best == '*') continue;   // 收藏星标：不是数字，跳过

                if (best == '\0' || bestValue < 0.70)
                    return (null, sb.ToString() + "?", true);

                sb.Append(best);
            }

            string text = sb.ToString();
            if (text.Length == 0)
                return (1, "", false);

            if (int.TryParse(text, out int quantity))
                return (quantity, text, false);

            return (null, text + "?", true);
        }

        private static List<byte[]> ExtractGlyphs(Mat cell)
        {
            using Mat hsv = new Mat();
            Cv2.CvtColor(cell, hsv, ColorConversionCodes.BGR2HSV);

            int cols = cell.Cols;
            int rows = cell.Rows;
            int len = cols * rows * 3;
            var hsvBuf = new byte[len];
            Marshal.Copy(hsv.Data, hsvBuf, 0, len);

            // 数字条掩码：[5:20, 7:60]（参考单元格坐标）
            int y0 = Math.Min(5, rows);
            int y1 = Math.Min(20, rows);
            int x0 = Math.Min(7, cols);
            int x1 = Math.Min(60, cols);
            int sw = Math.Max(0, x1 - x0);
            int sh = Math.Max(0, y1 - y0);
            if (sw <= 0 || sh <= 0) return new List<byte[]>();

            var mask = new bool[sh * sw];
            for (int y = 0; y < sh; y++)
            {
                int row = (y + y0) * cols * 3;
                for (int x = 0; x < sw; x++)
                {
                    int i = row + (x + x0) * 3;
                    int h = hsvBuf[i];
                    int s = hsvBuf[i + 1];
                    int v = hsvBuf[i + 2];
                    mask[y * sw + x] = h >= 12 && h <= 38 && v > 150 && s > 70;
                }
            }

            // 8 邻域连通域
            var visited = new bool[sh * sw];
            var comps = new List<(int X, byte[] Canvas)>();
            var stack = new Stack<int>();
            var pixels = new List<int>();

            for (int sy = 0; sy < sh; sy++)
            {
                for (int sx = 0; sx < sw; sx++)
                {
                    int start = sy * sw + sx;
                    if (!mask[start] || visited[start]) continue;

                    pixels.Clear();
                    stack.Push(start);
                    visited[start] = true;
                    int minX = sx, maxX = sx, minY = sy, maxY = sy, area = 0;

                    while (stack.Count > 0)
                    {
                        int p = stack.Pop();
                        pixels.Add(p);
                        int py = p / sw;
                        int px = p % sw;
                        area++;
                        if (px < minX) minX = px;
                        if (px > maxX) maxX = px;
                        if (py < minY) minY = py;
                        if (py > maxY) maxY = py;

                        for (int dy = -1; dy <= 1; dy++)
                        {
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                if (dx == 0 && dy == 0) continue;
                                int nx = px + dx;
                                int ny = py + dy;
                                if (nx < 0 || ny < 0 || nx >= sw || ny >= sh) continue;
                                int np = ny * sw + nx;
                                if (mask[np] && !visited[np])
                                {
                                    visited[np] = true;
                                    stack.Push(np);
                                }
                            }
                        }
                    }

                    int w = maxX - minX + 1;
                    int h = maxY - minY + 1;
                    if (h < 8 || h > 12 || w < 4 || w > 9 || area < 12) continue;

                    // 画布 14×9，字形放在 (2,1)，超出部分裁掉（与原型一致）
                    var canvas = new byte[CanvasPixels];
                    foreach (int p in pixels)
                    {
                        int py = p / sw;
                        int px = p % sw;
                        int yy = py - minY;
                        int xx = px - minX;
                        if (yy < 0 || yy >= 12 || xx < 0 || xx >= 8) continue;
                        canvas[(2 + yy) * CanvasW + (1 + xx)] = 1;
                    }

                    comps.Add((minX, canvas));
                }
            }

            return comps.OrderBy(c => c.X).Select(c => c.Canvas).ToList();
        }

        private static double Similarity(byte[] a, int aOnes, byte[] b)
        {
            int bOnes = 0;
            for (int i = 0; i < CanvasPixels; i++) bOnes += b[i];
            double den = Math.Sqrt((double)aOnes * bOnes);
            if (den == 0) return 0;

            double best = 0;
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int sum = 0;
                    for (int y = 0; y < CanvasH; y++)
                    {
                        int sy = (y - dy + CanvasH) % CanvasH;
                        int rowA = y * CanvasW;
                        int rowB = sy * CanvasW;
                        for (int x = 0; x < CanvasW; x++)
                        {
                            if (a[rowA + x] == 0) continue;
                            int sx = (x - dx + CanvasW) % CanvasW;
                            sum += b[rowB + sx];
                        }
                    }
                    double v = sum / den;
                    if (v > best) best = v;
                }
            }
            return best;
        }
    }
}

