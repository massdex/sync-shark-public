using System.Windows;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>Projects the pair snapshot into the shared row's display fields.</summary>
public sealed class PairHeaderConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values,Type targetType,object parameter,System.Globalization.CultureInfo culture) => values[0] is PairInfo row
        ? new { IsPairHeader=true, Title=row.Definition.Name, OpenPathCommand=values.Length>2 && values[2] is Presentation.AsyncRelayCommand rename ? new Presentation.AsyncRelayCommand(_=>rename.ExecuteAsync(row)) : null, IconName="computer", SecondIconName="dropbox", Subtitle=row.Definition.LocalRoot+Environment.NewLine+Text.DesktopText.Format("PairAccountFormat",row.Definition.RemoteRoot,Text.DesktopText.AccountLabel(values[1] as IReadOnlyDictionary<string,string>,row.Definition.ConnectionId)) } : DependencyProperty.UnsetValue;
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
