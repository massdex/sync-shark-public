using System.Globalization;
using System.Windows.Data;

namespace Massdex.SyncShark.Desktop.Presentation.Converters;

/// <summary>Shows the current directory label for the card's own connection; with the parameter Choice, the one of a list to pick from.</summary>
public sealed class AccountLabelConverter : IMultiValueConverter
{
    /// <inheritdoc />
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture) {
        if (values[0] is not string id) return string.Empty;
        var names = values[1] as IReadOnlyDictionary<string,string>;
        var label = Equals(parameter, nameof(AccountName.Choice)) ? AccountName.Choice(names,id) : AccountName.Label(names,id);
        return values.Length > 2 && values[2] is string pair ? ClientText.Format(ClientKey.PairAccountFormat,pair,label) : label;
    }
    /// <inheritdoc />
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture) => throw new NotSupportedException();
}
