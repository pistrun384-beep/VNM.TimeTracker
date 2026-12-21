using System.Globalization;
using System.Windows.Data;

namespace VNM.TimeTracker.Desktop;

public sealed class ControlOpacityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        // IsEnabled is inherited from the whole form during a read. Keep both
        // active and already disabled controls at their previous brightness.
        if (values[0] is true) return Binding.DoNothing;
        return values[1] is false ? 0.55 : 1.0;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
