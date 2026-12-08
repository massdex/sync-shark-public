using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>A folder's proposed outcome. Editing a row does not send a command.</summary>
public sealed class FolderChangeRow : ObservableObject
{
    public sealed record Option(string Value, string Key, bool Enabled=true) { public string Text => DesktopText.Get(Key); }
    internal static readonly Option Synced = new(FolderStateChange.Synced, "FolderSynced"), Pc = new(FolderStateChange.PcOnly, "FolderPcOnly"), Dropbox = new(FolderStateChange.DropboxOnly, "FolderDropboxOnly"), Both = new(FolderStateChange.NotSynced, "FolderNotSynced");
    private Option outcome;
    public FolderChangeRow(string path, Option current, Option proposed) { Path=path; Current=current; outcome=proposed; }
    public string Path { get; }
    public Option Current { get; private set; }
    public string CurrentText => DesktopText.Format("FolderCurrent", Current.Text);
    internal static Option State(string value) => value switch { FolderStateChange.Synced=>Synced, FolderStateChange.PcOnly=>Pc, FolderStateChange.DropboxOnly=>Dropbox, FolderStateChange.NotSynced=>Both, _=>throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed))) };
    public IReadOnlyList<Option> Outcomes { get; private set; }=[];
    public Option Outcome { get => outcome; set { if (Outcomes.Contains(value) && SetProperty(ref outcome,value)) OnPropertyChanged(nameof(ShowChoices)); } }
    public SyncChoices Choices { get; } = new();
    public bool ShowChoices => Current == Both && Outcome == Synced;
    public string? Explanation { get; private set; }
    public string? Counts { get; private set; }
    public string? Nested { get; private set; }
    internal void ApplyPreview(FolderStateOutcome info) {
        var reachable=info.Reachable.Select(State).ToArray();
        if(info.State!=Outcome.Value || !reachable.Contains(Outcome)) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Stale)));
        Current=State(info.Displayed); Outcomes=reachable;
        Explanation=DesktopText.Get(info.Outcome switch { FolderStateOutcome.None=>"FolderNoChange", FolderStateOutcome.StopSync=>"FolderKeepBoth", FolderStateOutcome.RemovePc=>"FolderRecyclePc", FolderStateOutcome.RemoveDropbox=>"FolderRemoveDropbox", FolderStateOutcome.CopyToPc=>"FolderCopyDropbox", FolderStateOutcome.CopyToDropbox=>"FolderCopyPc", FolderStateOutcome.SyncAgain=>"FolderRejoin", _=>throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed))) });
        var counts=info.Files is >=0 && info.Bytes is >=0 ? DesktopText.Format("FolderCounts",info.Files,DesktopText.FormatSize((ulong)info.Bytes.Value)) : null;
        Counts=counts==null || info.Counts==FolderStateOutcome.NotKnown ? DesktopText.Get("FolderUnknown") : info.Counts==FolderStateOutcome.LastKnown ? DesktopText.Format("FolderLastKnown",counts) : counts;
        if(info.Outcome is FolderStateOutcome.RemoveDropbox or FolderStateOutcome.RemovePc && counts!=null && info.Counts!=FolderStateOutcome.NotKnown) Counts=DesktopText.Format("FolderRemovalCounts",Counts);
        Nested=string.Join(Environment.NewLine,info.Replaced.Select(p=>DesktopText.Format("FolderReplaced",p)));
        OnPropertyChanged(nameof(CurrentText)); OnPropertyChanged(nameof(Outcomes)); OnPropertyChanged(nameof(ShowChoices)); OnPropertyChanged(nameof(Explanation)); OnPropertyChanged(nameof(Counts)); OnPropertyChanged(nameof(Nested));
    }
}
