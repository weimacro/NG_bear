using System;
using System.Globalization;
using System.Windows.Data;

namespace NG_bear.Converters
{
    // bool → 不透明度：true 显示（1.0），false 隐藏（0.0，但仍占位、可点）
    public class BoolToOpacityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? 1.0 : 0.0;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
