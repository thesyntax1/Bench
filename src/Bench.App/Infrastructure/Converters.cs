using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Bench.App.Infrastructure;

/// <summary>
/// Visible for true, non-null, non-empty text, non-zero numbers and non-empty lists.
/// Pass the parameter "not" to invert.
/// </summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value switch
        {
            null => false,
            bool flag => flag,
            string text => text.Length > 0,
            int number => number != 0,
            ICollection list => list.Count > 0,
            _ => true,
        };
        return visible != (parameter as string == "not") ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Two-way match between a value and the parameter, for groups of radio buttons.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}
