using NG_bear.core.Scripting;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;

namespace NG_bear.Views.Converters
{
    /// <summary>
    /// 字符串 → Wpf.Ui 图标。脚本里的图标名是数据，不能直接写进 XAML，
    /// 这里统一做一次转换并把认不出来的名字兜底成代码图标，避免运行期解析异常。
    /// </summary>
    public sealed class StringToSymbolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string name && Enum.TryParse(name, ignoreCase: true, out SymbolRegular symbol))
                return symbol;

            return SymbolRegular.Code24;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>脚本里的布尔参数以 "true"/"false" 字符串存储，这里给 CheckBox 用。</summary>
    public sealed class StringBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is string text && bool.TryParse(text, out bool result) && result;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? "true" : "false";
    }

    /// <summary>模板相对路径 → 友好显示名（去掉目录和扩展名，供下拉框和摘要用）。</summary>
    public sealed class TemplateDisplayNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is string key ? ScriptCatalog.TemplateDisplayName(key) : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>脚本里存的按键名 → 友好显示名（SPACE → 空格等）。</summary>
    public sealed class KeyNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is string key ? ScriptCatalog.KeyDisplayName(key) : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// 模板相对路径 → 缩略图（鼠标悬停下拉框时显示）。
    /// 图片按 200px 宽解码并缓存，避免每次悬停都读盘；找不到文件返回 null，工具提示里只显示路径。
    /// </summary>
    public sealed class TemplateThumbnailConverter : IValueConverter
    {
        private static readonly Dictionary<string, BitmapImage?> Cache = new(StringComparer.OrdinalIgnoreCase);

        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string key || string.IsNullOrWhiteSpace(key)) return null;

            if (Cache.TryGetValue(key, out BitmapImage? cached)) return cached;

            BitmapImage? image = null;
            string? path = ScriptTemplateLibrary.ResolveAmbient(key);

            if (path != null)
            {
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 200;
                    bitmap.UriSource = new Uri(path);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    image = bitmap;
                }
                catch
                {
                    image = null;
                }
            }

            Cache[key] = image;
            return image;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
