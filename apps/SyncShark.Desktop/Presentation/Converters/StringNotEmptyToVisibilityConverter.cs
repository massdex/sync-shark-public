using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Massdex.SyncShark.Desktop.Presentation.Converters;

/// <summary>Visible when the string has content; collapsed for null or empty.</summary>
public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    /// <summary>Shows the element only for a nonempty string.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <inheritdoc />
    /// <summary>Rejects reverse conversion because this binding is display-only.</summary>
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
