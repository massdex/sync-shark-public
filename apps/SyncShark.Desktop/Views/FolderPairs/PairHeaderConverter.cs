using System.Windows;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>Projects the pair snapshot into the shared row's display fields; a pair that another device reported shows its state and no action.</summary>
public sealed class PairHeaderConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values,Type targetType,object parameter,System.Globalization.CultureInfo culture)
    {
        if (values[0] is not PairInfo row) return DependencyProperty.UnsetValue;
        var pair=row.Definition;
        var service=ClientText.Service(pair);
        var drive=service==ClientKey.GoogleDrive;
        var away=values.ElementAtOrDefault(3) is true;
        // A creation reply gives the draft its ID before the host lists it with status facts.
        var pending=!away && (PairDraft.IsUnsaved(pair) || row is { Notices:null, ObservationAttached:null, Running:false });
        var rename=away ? null : values.ElementAtOrDefault(2) as Presentation.AsyncRelayCommand;
        // A Google Drive pair holds no folder name.
        var remote=ClientText.Format(ClientKey.PairAccountFormat,drive ? ClientText.Get(service) : pair.RemoteRoot,AccountName.Label(values[1] as IReadOnlyDictionary<string,string>,pair.ConnectionId));
        return new {
            IsPairHeader=true,
            Title=pair.Name,
            Service=service,
            OpenPathCommand=rename==null ? null : new Presentation.AsyncRelayCommand(_=>rename.ExecuteAsync(row),null,error=>global::SyncShark.Cli.Shared.LogFiles.Result(nameof(PairHeaderConverter),error.GetType().Name,detail:error.Message)),
            IconName=Presentation.CommandGlyph.Device,
            SecondIconName=drive ? "cloud" : "dropbox",
            PairName=pending ? null : away ? OtherDevices.Word(row) : PairStateMapper.Word(row),
            Subtitle=pair.LocalRoot+Environment.NewLine+remote };
    }
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
