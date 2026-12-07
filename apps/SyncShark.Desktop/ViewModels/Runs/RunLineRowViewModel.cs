using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>A retained event, identified within its pair and log, not by its display text.</summary>
public sealed class RunLineRowViewModel(RunLine line, PairOption pair)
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
    public string PrimaryLabel => DesktopText.Get("ActivityDetails");
    public AsyncRelayCommand? PrimaryCommand { get; internal set; }
    public AsyncRelayCommand? OpenPairCommand { get; internal set; }
    public AsyncRelayCommand? OpenPathCommand { get; internal set; }
    public sealed record Field(string Label,string Value,AsyncRelayCommand? Command=null);
    public IEnumerable<Field> DetailFields => new Field[]{new(DesktopText.Get("Pair"),PairName,OpenPairCommand),new(DesktopText.Get("ActivitySequence"),line.Sequence.ToString()),new(DesktopText.Get("LogScope"),line.Log??""),new(DesktopText.Get("ActivityTime"),line.At?.ToLocalTime().ToString("G")??""),new(DesktopText.Get("ActivityKind"),line.Event.Kind.ToString()),new(DesktopText.Get("ActivityOperation"),line.Event.What),new(DesktopText.Get("RelativePath"),line.Event.Path,OpenPathCommand),new(DesktopText.Get("ActivityDetails"),DetailText),new(DesktopText.Get("ActivityOutcome"),line.Event.Outcome)}.Where(f=>f.Value.Length!=0);
}
