using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Massdex.SyncShark.Desktop.Presentation.Converters;

/// <summary>Visible when the boolean is false; the inverse of WPF's built-in converter.</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    /// <summary>Collapses the element for true and shows it otherwise.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is true ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <inheritdoc />
    /// <summary>Rejects reverse conversion because this binding is display-only.</summary>
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
