using System.Globalization;
using System.Windows.Data;

namespace VNM.TimeTracker.Desktop;

public sealed class StableControlStateConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        // WPF also clears IsMouseOver when a parent disables input.
        // Leave the last visual state alone until the input lock is released.
        return values[0] is true ? Binding.DoNothing : values[1];
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
