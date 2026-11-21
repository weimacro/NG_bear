using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace NG_bear.Views.Converters
{
    // bool 取反后再转 Visibility：true → Collapsed，false → Visible
    public class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is bool b && !b ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
