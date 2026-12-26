using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>A folder's proposed outcome. Editing a row does not send a command.</summary>
public sealed class FolderChangeRow : ObservableObject
{
    /// <summary>A folder state: its wire value and the words shown for it.</summary>
    public sealed record Option(string Value, string Text);
    internal static readonly Option Synced = State(FolderStateChange.Synced), Pc = State(FolderStateChange.PcOnly), Dropbox = State(FolderStateChange.DropboxOnly), Both = State(FolderStateChange.NotSynced);
    private Option outcome;
    private string stored;
    public FolderChangeRow(string path, Option current, Option proposed) { Path=path; Current=current; stored=current.Value; outcome=proposed; }
    public string Path { get; }
    public Option Current { get; private set; }
    public string CurrentText => ClientText.Format(ClientKey.FolderCurrent, Current.Text);
    internal static Option State(string value) => new(value, FolderChangeText.StateName(value, DesktopText.Device));
    public IReadOnlyList<Option> Outcomes { get; private set; }=[];
    /// <summary>A folder and something in it are in the same Save: the ticks decide their states, and the box only shows them.</summary>
    public bool Fixed { get; internal set; }
    public Option Outcome { get => outcome; set { if (Outcomes.Contains(value) && SetProperty(ref outcome,value)) OnPropertyChanged(nameof(ShowChoices)); } }
    public SyncChoices Choices { get; } = new() { Rejoin = true };
    public bool ShowChoices => FolderChangeBatch.OffersChoices(stored, Outcome.Value);
    public string? Explanation { get; private set; }
    public string? Counts { get; private set; }
    public string? Nested { get; private set; }
    internal void ApplyPreview(FolderStateOutcome info) {
        Current=State(info.Displayed); stored=info.Stored; Outcomes=Fixed ? [] : info.Reachable.Select(State).ToArray();
        Explanation=FolderChangeText.Explanation(info.Outcome,info.Path,DesktopText.Device);
        Counts=FolderChangeText.Counts(info);
        Nested=FolderChangeText.Nested(info);
        OnPropertyChanged(string.Empty); // Everything, which is no edit of Outcome.
    }
}
