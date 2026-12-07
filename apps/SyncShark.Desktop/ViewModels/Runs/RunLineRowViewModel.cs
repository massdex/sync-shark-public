using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Services;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>A retained event, identified within its pair and log, not by its display text.</summary>
public sealed class RunLineRowViewModel(RunLine line, PairOption pair) : ViewModelBase
{
    public RunLine Line => line;
    public string PairName => pair.Name;
    private bool Folder => line.Event.What is "CreateRemoteFolder" or "CreateLocalFolder";
    public string? FileName => line.IsPerFile && !Folder ? Path.GetFileName(line.Event.Path) : null;
    public bool IsCompletedEffect => DesktopText.IsCompletedEffect(line.Event);
    public string IconName => Folder ? "folder" : FileName != null ? "file" : IsMarker ? "sync" : "info";
    public string Title => line.IsPerFile && line.Event.Path.Length != 0 ? Path.GetFileName(line.Event.Path) : (IsMarker ? DesktopText.Get("RunKindRepair") : line.Event.What);
    public string Subtitle => line.IsPerFile && line.Event.Path.Length != 0 && line.Event.Path != Title ? DesktopText.ActionText(line.Event) + " \u2014 " + line.Event.Path : DesktopText.ActionText(line.Event);
    public string DetailText => line.Event.Detail;
    public DateTime? Day => line.At?.LocalDateTime.Date;
    public string? TimeText => line.At?.LocalDateTime.ToShortTimeString();
    internal bool IsMarker => line.Event.Kind == RunEventKind.Stage && line.Event.What == nameof(TextKey.StageRepair) && line.Event.Outcome is LogLine.InProgressOutcome or LogLine.EndedOutcome;
    public string PrimaryLabel => DesktopText.Get(IsMarker ? "ActivityDetails" : OpenPathCommand != null ? "OpenLocalFolder" : "CopyRelativePath");
    public string PrimaryIcon => IsMarker ? "detailRows" : OpenPathCommand != null ? "external" : "copy";
    public System.Windows.Visibility CopyVisibility => CopyPathCommand == null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public AsyncRelayCommand? CopyPathCommand { get; private set; }
    internal RunLineRowViewModel WithPathActions(PairDef? definition,IExternalActions external) {
        if(!line.IsPerFile || string.IsNullOrEmpty(line.Event.Path)) return this;
        CopyPathCommand=Command(()=>external.CopyText(line.Event.Path));
        if(definition?.Id == pair.PairId && line.Pair == pair.PairId && PathNames.IsWindowsTransferPath(line.Event.Path)) {
            var path=Path.Combine(definition.LocalRoot,line.Event.Path);
            if(PathNames.RelativeUnderLocalRoot(definition.LocalRoot,path)!=null)
                OpenPathCommand=Command(()=>external.OpenLocalFolder(Folder ? path : Path.GetDirectoryName(path)!));
        }
        PrimaryCommand=OpenPathCommand ?? CopyPathCommand;
        return this;
    }
    public AsyncRelayCommand? PrimaryCommand { get; internal set; }
    public AsyncRelayCommand? OpenPairCommand { get; internal set; }
    public AsyncRelayCommand? OpenPathCommand { get; internal set; }
    public sealed record Field(string Label,string Value,AsyncRelayCommand? Command=null);
    public IEnumerable<Field> DetailFields => new Field[]{new(DesktopText.Get("Pair"),PairName,OpenPairCommand),new(DesktopText.Get("LogScope"),line.Log??""),new(DesktopText.Get("ActivityTime"),line.At?.ToLocalTime().ToString("G")??""),new(DesktopText.Get("ActivityKind"),line.Event.Kind.ToString()),new(DesktopText.Get("ActivityOperation"),line.Event.What),new(DesktopText.Get("RelativePath"),line.Event.Path,OpenPathCommand),new(DesktopText.Get("ActivityDetails"),DetailText),new(DesktopText.Get("ActivityOutcome"),line.Event.Outcome)}.Where(f=>f.Value.Length!=0);
}
