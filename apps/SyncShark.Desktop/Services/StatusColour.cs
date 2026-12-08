using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The status palette for the notification icon and every status mark.</summary>
public sealed class StatusColour : IValueConverter
{
    internal static readonly SolidColorBrush TrayWorking = new(Color.FromRgb(232, 188, 116));

    internal static (SolidColorBrush Colour, string Badge) For(TrayState state) => state switch
    {
        TrayState.Watching => (Brushes.SeaGreen, "check"),
        TrayState.Working => (TrayWorking, "sync"),
        TrayState.Waiting => (Brushes.OrangeRed, "history"),
        TrayState.NeedsAttention or TrayState.Refused or TrayState.Unreachable => (Brushes.Firebrick, "attention"),
        TrayState.Paused => (Brushes.Gray, "pause"),
        TrayState.Starting or TrayState.Updating => (Brushes.Gray, "sync"),
        _ => (Brushes.Gray, "info"),
    };

    /// <inheritdoc/>
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var mark = For(value is TrayState state ? state : TrayState.Unreachable);
        return targetType == typeof(string) ? mark.Badge : mark.Colour;
    }

    /// <inheritdoc/>
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
