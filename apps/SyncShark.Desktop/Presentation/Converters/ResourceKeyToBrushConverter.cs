using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Massdex.SyncShark.Desktop.Presentation.Converters;

/// <summary>Turns a theme resource key into its brush, so view models stay free of WPF types.</summary>
public sealed class ResourceKeyToBrushConverter : IValueConverter
{
    /// <inheritdoc />
    /// <summary>Resolves the named theme brush or returns gray if unavailable.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string key && Application.Current?.TryFindResource(key) is Brush brush)
        {
            return brush;
        }

        return Brushes.Gray;
    }

    /// <inheritdoc />
    /// <summary>Rejects reverse conversion because this binding is display-only.</summary>
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
