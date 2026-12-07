using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Services;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>A retained event, identified within its pair and log, not by its display text.</summary>
public sealed class RunLineRowViewModel(RunLine line, PairOption pair, RunHistory? run=null) : ViewModelBase
{
    public RunLine Line => line;
    public RunHistory? Run => run;
    public AsyncRelayCommand? ShowEvents { get; internal set; }
    public string PairName => pair.Name;
    private bool Folder => line.Event.What is "CreateRemoteFolder" or "CreateLocalFolder";
    public string? FileName => line.IsPerFile && !Folder ? Path.GetFileName(line.Event.Path) : null;
    public bool IsCompletedEffect => DesktopText.IsCompletedEffect(line.Event);
    public string IconName => Folder ? "folder" : FileName != null ? "file" : "info";
    public TrayState? MarkState => run?.Outcome switch {
        null => null, RunHistory.Completed => TrayState.Watching, RunHistory.Running => TrayState.Working,
        RunHistory.Paused => TrayState.Paused, RunHistory.ServiceStopped or RunHistory.Quit => TrayState.Off, _ => TrayState.NeedsAttention };
    public string Title => run != null ? DesktopText.Get(run.Kind == RunHistory.AutoSync ? "RunKindAutoSync" : "RunKindRepair") :
        (line.IsPerFile || line.Event.Kind == RunEventKind.Failed) && line.Event.Path.Length != 0 ? Path.GetFileName(line.Event.Path) :
        line.Event.Kind switch { RunEventKind.Wait => DesktopText.Get("ActivityWaitTitle"), RunEventKind.Failed => DesktopText.Get("ActivityFailureTitle"), _ => line.Event.What };
    public string RowToolTip => line.Event.Path.Length == 0 ? Title : line.Event.Path;
    public string? SizeText => !Folder && line.Event.Size is long bytes && bytes >= 0 ? DesktopText.FormatSize((ulong)bytes) : null;
    private readonly (string Lead, string Tail) directory = SplitDirectory(line);
    public string Subtitle => SubtitleLead + SubtitleTail;
    public string SubtitleLead => run != null ? OutcomeText + " — " + Counts : directory.Lead.Length == 0 ? DesktopText.ActionText(line.Event) :
        DesktopText.Format("ActivityFolderFormat", DesktopText.ActionText(line.Event), directory.Lead);
    public string SubtitleTail => directory.Tail;
    private static (string, string) SplitDirectory(RunLine line) {
        var path = line.IsPerFile || line.Event.Kind == RunEventKind.Failed ? PathNames.Parent(line.Event.Path) : "";
        var last = PathNames.LastSeparator(path);
        return last <= 0 ? (path, "") : (path[..last], path[last..]);
    }
    private string TriggerText => DesktopText.Get(run!.Trigger == LogLine.Requested ? "RunRequested" : "RunAutomatic");
    private string OutcomeText => DesktopText.Get(run!.Outcome switch {
        RunHistory.Completed=>"RunOutcomeCompleted",RunHistory.Running=>"RunOutcomeRunning",RunHistory.Failure=>"RunOutcomeFailed",
        RunHistory.Paused=>"RunOutcomeStoppedByPause",RunHistory.ServiceStopped=>"RunOutcomeStoppedByHostStop",RunHistory.Quit=>"Quit",_=>"RunUnexpected" });
    private string Counts => run!.Outcome is RunHistory.Running or RunHistory.Unexpected ? DesktopText.Get("NotAvailableYet") : DesktopText.Format("RunCounts",run.Uploads,run.Downloads,run.Deletions,run.Moves,run.Failed);
    public string DetailText => run == null ? line.Event.Detail : TriggerText;
    public DateTimeOffset? At => line.At;
    public DateTime? Day => line.At?.LocalDateTime.Date;
    public string? ExactTime => line.At?.LocalDateTime.ToString("G");
    public string? TimeText => line.At?.LocalDateTime.ToShortTimeString();
    public string PrimaryLabel => DesktopText.Get(OpenPathCommand != null ? "OpenLocalFolder" : "CopyRelativePath");
    public string PrimaryIcon => OpenPathCommand != null ? "external" : "copy";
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
    public IEnumerable<Field> DetailFields => run != null ? new Field[]{new(DesktopText.Get("Pair"),PairName),new(DesktopText.Get("ActivityKind"),Title),
        new(DesktopText.Get("RunTrigger"),TriggerText),new(DesktopText.Get("RunStarted"),RunRowViewModel.LocalTime(run.Start)),
        new(DesktopText.Get("RunEnded"),run.Outcome is RunHistory.Running or RunHistory.Unexpected ? OutcomeText : RunRowViewModel.LocalTime(line.At)),
        new(DesktopText.Get("ActivityOutcome"),OutcomeText),new(DesktopText.Get("RunTotals"),Counts)} : new Field[]{new(DesktopText.Get("Pair"),PairName),new(DesktopText.Get("ActivitySequence"),line.Sequence.ToString()),new(DesktopText.Get("LogScope"),line.Log??""),new(DesktopText.Get("ActivityTime"),ExactTime??""),new(DesktopText.Get("ActivityKind"),line.Event.Kind.ToString()),new(DesktopText.Get("ActivityOperation"),line.Event.What),new(DesktopText.Get("RelativePath"),line.Event.Path,OpenPathCommand),new(DesktopText.Get(DesktopText.HasMovePaths(line.Event) ? "PreviousPath" : "ActivityDetails"),DetailText),new(DesktopText.Get("ActivityOutcome"),line.Event.Outcome),new(DesktopText.Get("ActivitySize"),SizeText??"")}.Where(f=>f.Value.Length!=0);
}
