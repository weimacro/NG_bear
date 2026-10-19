using System;
using System.Globalization;
using System.Windows.Data;

namespace NG_bear.Converters
{
    // bool 取反：true → false，false → true（用于 IsHitTestVisible）
    public class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && !b;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
