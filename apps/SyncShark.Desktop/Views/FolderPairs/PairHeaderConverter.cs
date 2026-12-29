using System.Windows;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>Projects the pair snapshot into the shared row's display fields; a pair that another device reported shows its state and no action.</summary>
public sealed class PairHeaderConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values,Type targetType,object parameter,System.Globalization.CultureInfo culture) => values[0] is PairInfo row && (values.ElementAtOrDefault(3) is true ? PairStateMapper.Map([row]) : (TrayState?)null) is var state
        ? new { IsPairHeader=true, Title=row.Definition.Name, OpenPathCommand=state==null && values.Length>2 && values[2] is Presentation.AsyncRelayCommand rename ? new Presentation.AsyncRelayCommand(_=>rename.ExecuteAsync(row),null,error=>global::SyncShark.Cli.Shared.LogFiles.Result(nameof(PairHeaderConverter),error.GetType().Name,detail:error.Message)) : null, IconName=Presentation.CommandGlyph.Device, SecondIconName="dropbox", MarkState=state, PairName=state is {} reported ? OtherDevices.StateText(reported, row) : null, Subtitle=row.Definition.LocalRoot+Environment.NewLine+ClientText.Format(ClientKey.PairAccountFormat,row.Definition.RemoteRoot,AccountName.Label(values[1] as IReadOnlyDictionary<string,string>,row.Definition.ConnectionId)) } : DependencyProperty.UnsetValue;
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
