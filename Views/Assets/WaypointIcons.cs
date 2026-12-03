using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NG_bear.Views.Assets
{
    /// <summary>
    /// 标点图标目录：内置 Emoji + 随程序发布的 Assets/Mapioc 图片 + 用户自己上传的图片。
    /// Waypoint.Icon 里 Emoji 原样保存，图片保存文件名；
    /// 用户上传的图片存到 %AppData%\NG_bear\icons，不写进程序目录。
    /// </summary>
    public static class WaypointIcons
    {
        public static readonly string[] Emoji = { "📍", "⛏️", "🏕️", "🏠", "⚔️" };

        private static readonly HashSet<string> ImageExtensions =
            new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

        private static readonly Dictionary<string, ImageSource> ImageCache = new();

        // 主窗口使用的灰度图标（图片和 Emoji 都折算成黑白灰）
        private static readonly Dictionary<string, ImageSource> IconCache = new();

        // 内置图标（随程序发布）
        private static readonly string BuiltInDirectory =
            Path.Combine(AppContext.BaseDirectory, "Assets", "Mapioc");

        // 用户上传的图标（用户数据目录，避免把游戏资源打包进程序）
        private static readonly string CustomDirectory =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NG_bear", "icons");

        /// <summary>
        /// 全部可选图标：先 Emoji，再内置图片，最后用户上传的图片。
        /// 每次调用都重新枚举，上传后不用重启就能看到。
        /// </summary>
        public static IReadOnlyList<string> GetAll()
        {
            var list = new List<string>(Emoji);
            list.AddRange(ImageFileNames(BuiltInDirectory));
            list.AddRange(ImageFileNames(CustomDirectory));
            return list;
        }

        private static IEnumerable<string> ImageFileNames(string directory)
        {
            if (!Directory.Exists(directory)) return Array.Empty<string>();

            return Directory.GetFiles(directory)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f)))
                .Select(Path.GetFileName)
                .OfType<string>()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static bool IsImageIcon(string? icon)
        {
            return !string.IsNullOrEmpty(icon) && ImageExtensions.Contains(Path.GetExtension(icon));
        }

        /// <summary>图片图标返回 ImageSource（带缓存）；Emoji 或找不到文件返回 null</summary>
        public static ImageSource? LoadImage(string? icon)
        {
            if (!IsImageIcon(icon)) return null;

            if (ImageCache.TryGetValue(icon!, out var cached)) return cached;

            // 先找用户上传的，再找内置的，同名时以用户文件为准
            foreach (var directory in new[] { CustomDirectory, BuiltInDirectory })
            {
                var path = Path.Combine(directory, icon!);
                if (!File.Exists(path)) continue;

                var image = LoadBitmap(path);
                if (image != null) ImageCache[icon!] = image;
                return image;
            }

            return null;
        }

        private static ImageSource? LoadBitmap(string path)
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 主窗口专用图标：图片图标与 Emoji 都按原样显示（Emoji 先渲染成位图）。
        /// HUD 仍用 <see cref="LoadImage"/>。
        /// </summary>
        public static ImageSource? LoadIcon(string? icon)
        {
            if (string.IsNullOrEmpty(icon)) return null;
            if (IconCache.TryGetValue(icon, out var cached)) return cached;

            ImageSource? result = IsImageIcon(icon)
                ? LoadImage(icon)
                : RenderTextIcon(icon);

            if (result != null) IconCache[icon] = result;
            return result;
        }

        /// <summary>把 Emoji 文字渲染成位图；文件字体缺失等异常时返回 null</summary>
        private static ImageSource? RenderTextIcon(string text)
        {
            try
            {
                var typeface = new Typeface(
                    new FontFamily("Segoe UI Emoji"),
                    FontStyles.Normal,
                    FontWeights.Normal,
                    FontStretches.Normal);

                var formatted = new FormattedText(
                    text,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    56.0,
                    Brushes.White,
                    1.0);

                int width = Math.Max(1, (int)Math.Ceiling(formatted.WidthIncludingTrailingWhitespace));
                int height = Math.Max(1, (int)Math.Ceiling(formatted.Height));

                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawText(formatted, new Point(0, 0));

                var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                target.Render(visual);
                target.Freeze();

                return target;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>把用户选择的图片复制到用户图标目录，返回保存后的文件名；失败返回 null</summary>
        public static string? ImportCustomIcon(string sourcePath)
        {
            try
            {
                var extension = Path.GetExtension(sourcePath);
                if (!ImageExtensions.Contains(extension)) return null;

                Directory.CreateDirectory(CustomDirectory);

                var fileName = $"custom_{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
                File.Copy(sourcePath, Path.Combine(CustomDirectory, fileName), overwrite: false);
                return fileName;
            }
            catch
            {
                return null;
            }
        }
    }
}
