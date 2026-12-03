using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AutoTest.Desktop.Shell;

/// <summary>Only KEY Hold needs the convenient twenty-switch picker.</summary>
public sealed class KeyHoldVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture) => string.Equals(value as string, "KeyHold",
            StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => Binding.DoNothing;
}
