using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The status palette for the notification icon and every status mark.</summary>
public sealed class StatusColour : IValueConverter
{
    private static readonly SolidColorBrush Working = new(Color.FromRgb(232, 188, 116));

    internal static (SolidColorBrush Colour, string Badge) For(TrayState state) => (PairStateMapper.Tone(state) switch
    {
        StatusTone.Good => Brushes.SeaGreen,
        StatusTone.Working => Working,
        StatusTone.Waiting => Brushes.OrangeRed,
        StatusTone.Attention => Brushes.Firebrick,
        _ => Brushes.Gray,
    }, PairStateMapper.Glyph(state));

    /// <inheritdoc/>
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var mark = For(value is TrayState state ? state : TrayState.Unreachable);
        return targetType == typeof(string) ? mark.Badge : mark.Colour;
    }

    /// <inheritdoc/>
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
