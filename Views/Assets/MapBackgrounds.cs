using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NG_bear.Views.Assets
{
    /// <summary>
    /// 标点地图底图：assets/treasure_map 下按世界配置的整张地图截图。
    /// 配了底图的世界不再画经纬网格，没配的保持原来的网格背景。
    /// </summary>
    public static class MapBackgrounds
    {
        // 世界名 → 底图文件名（没列出的世界就用网格）
        private static readonly Dictionary<string, string> WorldImages = new()
        {
            ["天空之城"] = "skycity_land.png",
            ["暮色森林"] = "twilight_forest.png",
            ["极寒之境"] = "polar.png",
            ["炽热大陆"] = "desert.png",
            ["遗忘之境"] = "hellworld.png",
            ["无界之地"] = "dragon_map_bg.png",
            ["艾芙海姆"] = "elfheim_land.png",
            ["尼伯龙根"] = "nibelungen.png",
            ["无尽之海"] = "endless_sea.png",
            ["群星之界"] = "starsworld.png",
            ["米德加德"] = "midgard.png"
        };

        private static readonly Dictionary<string, ImageSource> Cache = new();

        private static readonly string ImageDirectory =
            Path.Combine(AppContext.BaseDirectory, "Assets", "treasure_map");

        /// <summary>取该世界的底图；没有配置或文件缺失时返回 null（调用方退回网格）</summary>
        public static ImageSource? Load(string? worldName)
        {
            if (string.IsNullOrEmpty(worldName) ||
                !WorldImages.TryGetValue(worldName, out var fileName))
            {
                return null;
            }

            if (Cache.TryGetValue(worldName, out var cached)) return cached;

            try
            {
                var path = Path.Combine(ImageDirectory, fileName);
                if (!File.Exists(path)) return null;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                Cache[worldName] = bitmap;
                return bitmap;
            }
            catch
            {
                return null;
            }
        }
    }
}
