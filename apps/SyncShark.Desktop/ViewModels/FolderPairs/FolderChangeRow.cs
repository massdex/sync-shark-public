using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>A folder's proposed outcome. Editing a row does not send a command.</summary>
public sealed class FolderChangeRow : ObservableObject
{
    /// <summary>A folder state or first-sync choice: its wire value and the words shown for it.</summary>
    public sealed record Option(string Value, string Text);
    internal static readonly Option Synced = State(FolderStateChange.Synced), Pc = State(FolderStateChange.PcOnly), Dropbox = State(FolderStateChange.DropboxOnly), Both = State(FolderStateChange.NotSynced);
    private Option outcome;
    public FolderChangeRow(string path, Option current, Option proposed) { Path=path; Current=current; outcome=proposed; }
    public string Path { get; }
    public Option Current { get; private set; }
    public string CurrentText => DesktopText.Format("FolderCurrent", Current.Text);
    internal static Option State(string value) => new(value, FolderChangeText.StateName(value, DesktopText.Device));
    public IReadOnlyList<Option> Outcomes { get; private set; }=[];
    public Option Outcome { get => outcome; set { if (Outcomes.Contains(value) && SetProperty(ref outcome,value)) OnPropertyChanged(nameof(ShowChoices)); } }
    public SyncChoices Choices { get; } = new();
    public bool ShowChoices => FolderChangeBatch.OffersChoices(Current.Value, Outcome.Value);
    public string? Explanation { get; private set; }
    public string? Counts { get; private set; }
    public string? Nested { get; private set; }
    internal void ApplyPreview(FolderStateOutcome info) {
        var reachable=info.Reachable.Select(State).ToArray();
        if(info.State!=Outcome.Value || !reachable.Contains(Outcome)) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Stale)));
        Current=State(info.Displayed); Outcomes=reachable;
        Explanation=FolderChangeText.Explanation(info.Outcome,DesktopText.Device,DesktopText.Bin);
        Counts=FolderChangeText.Counts(info);
        Nested=FolderChangeText.Nested(info);
        OnPropertyChanged(nameof(CurrentText)); OnPropertyChanged(nameof(Outcomes)); OnPropertyChanged(nameof(ShowChoices)); OnPropertyChanged(nameof(Explanation)); OnPropertyChanged(nameof(Counts)); OnPropertyChanged(nameof(Nested));
    }
}
