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
    private bool Folder => ActivityMatch.IsFolder(line.Event);
    public string? FileName => RunLineText.FileName(line);
    public bool IsCompletedEffect => RunEventText.IsCompletedEffect(line.Event);
    public string IconName => RunLineText.Icon(line);
    public TrayState? MarkState => RunLineText.Mark(run);
    public string Title => RunLineText.Title(line, run);
    public string RowToolTip => line.Event.Path.Length == 0 ? Title : line.Event.Path;
    public string? SizeText => RunLineText.Size(line);
    public string Subtitle => RunLineText.Subtitle(line, run, DesktopText.Device, DesktopText.Bin);
    public string DetailText => RunLineText.Detail(line, run);
    /// <summary>
    /// Whether the activity search finds this row: by its pair, its event kind and its recorded words (a run's recorded kind and
    /// outcome), then by the shown words the recorded ones lack: a run's shown text read as one, so a phrase can span title and
    /// outcome, and a line's action text and non-file title. Cheaper tests run first.
    /// </summary>
    internal bool Matches(string search) => search.Length == 0 || Has(PairName, search) || Has(line.Event.Kind.ToString(), search)
        || (run == null ? Has(line.Text, search) || Has(Subtitle, search) || !line.IsPerFile && Has(Title, search)
            : Has(run.Kind, search) || Has(run.Outcome, search) || Has(Title + " " + Subtitle + " " + DetailText, search));
    private static bool Has(string words, string search) => words.Contains(search, StringComparison.CurrentCultureIgnoreCase);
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
        new(DesktopText.Get("RunTrigger"),RunLineText.Trigger(run)),new(DesktopText.Get("RunStarted"),RunLineText.LocalTime(run.Start)),
        new(DesktopText.Get("RunEnded"),run.Outcome is RunHistory.Running or RunHistory.Unexpected ? RunLineText.Outcome(run) : RunLineText.LocalTime(line.At)),
        new(DesktopText.Get("ActivityOutcome"),RunLineText.Outcome(run)),new(DesktopText.Get("RunTotals"),RunLineText.Counts(run))} : new Field[]{new(DesktopText.Get("Pair"),PairName),new(DesktopText.Get("ActivitySequence"),line.Sequence.ToString()),new(DesktopText.Get("LogScope"),line.Log??""),new(DesktopText.Get("ActivityTime"),ExactTime??""),new(DesktopText.Get("ActivityKind"),line.Event.Kind.ToString()),new(DesktopText.Get("ActivityOperation"),line.Event.What),new(DesktopText.Get("RelativePathTitle"),line.Event.Path,OpenPathCommand),new(DesktopText.Get(RunEventText.HasMovePaths(line.Event) ? "PreviousPath" : "ActivityDetails"),DetailText),new(DesktopText.Get("ActivityOutcome"),line.Event.Outcome),new(DesktopText.Get("ActivitySize"),SizeText??"")}.Where(f=>f.Value.Length!=0);
}
