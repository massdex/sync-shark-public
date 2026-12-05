using System.Globalization;
using System.Windows.Data;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Presentation.Converters;

/// <summary>Shows the current directory label for the card's own connection.</summary>
public sealed class AccountLabelConverter : IMultiValueConverter
{
    /// <inheritdoc />
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture) =>
        values[0] is string id ? DesktopText.AccountLabel(values[1] as IReadOnlyDictionary<string,string>,id) : string.Empty;
    /// <inheritdoc />
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture) => throw new NotSupportedException();
}
