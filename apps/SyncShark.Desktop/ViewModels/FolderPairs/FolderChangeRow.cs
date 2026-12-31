using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>A folder's proposed outcome. A picker edit asks for a preview, never a save.</summary>
public sealed class FolderChangeRow : ObservableObject
{
    /// <summary>A folder state: its wire value and the words shown for it.</summary>
    public sealed record Option(string Value, string Text);
    internal static readonly Option Synced = State(FolderStateChange.Synced), Pc = State(FolderStateChange.PcOnly), Dropbox = State(FolderStateChange.DropboxOnly), Both = State(FolderStateChange.NotSynced);
    private Option outcome;
    private string stored;
    /// <summary>Pairs a planned state with the answers retained for this path.</summary>
    public FolderChangeRow(string path, Option current, Option proposed, SyncChoices? choices=null) { Choices=choices ?? new() { Rejoin=true }; Path=path; Current=current; stored=current.Value; outcome=proposed; }
    public string Path { get; }
    public Option Current { get; private set; }
    public string CurrentText => ClientText.Format(ClientKey.FolderCurrent, Current.Text);
    internal static Option State(string value, ClientKey service = ClientKey.Dropbox) => new(value, FolderChangeText.StateName(value, DesktopText.Device, service));
    public IReadOnlyList<Option> Outcomes { get; private set; }=[];
    internal Func<Option,Task>? Choose { get; set; }
    /// <summary>The planned state, including when it cannot be selected directly.</summary>
    public Option Outcome { get => outcome; set {
        if (value==null || !Outcomes.Contains(value) || value==Selection) return;
        if (Choose is {} choose) _=choose(value);
        else if (SetProperty(ref outcome,value)) { OnPropertyChanged(nameof(Selection)); OnPropertyChanged(nameof(ShowChoices)); }
    } }
    /// <summary>A dash has no selected item, even when this row will itself sync.</summary>
    public Option? Selection { get => PartlyTicked || !Outcomes.Contains(Outcome) ? null : Outcome; set { if(value!=null) Outcome=value; } }
    internal void RestoreSelection() => OnPropertyChanged(nameof(Selection));
    /// <summary>Whether some ticks inside differ from this folder's own ticks.</summary>
    public bool PartlyTicked { get; private set; }
    public SyncChoices Choices { get; }
    public bool ShowChoices => FolderChangeBatch.OffersChoices(stored, Outcome.Value);
    public string? Explanation { get; private set; }
    public string? Counts { get; private set; }
    public string? Nested { get; private set; }
    internal void ApplyPreview(FolderStateOutcome info, IEnumerable<string>? offered=null, bool partlyTicked=false) {
        var service = Choices.Service;
        Current=State(info.Displayed, service);
        stored=info.Stored;
        PartlyTicked=partlyTicked;
        Outcomes=(offered ?? info.Reachable).Select(value => State(value, service)).ToArray();
        outcome=State(outcome.Value, service);
        Explanation=FolderChangeText.Explanation(info.Outcome,info.Path,DesktopText.Device,service);
        Counts=FolderChangeText.Counts(info, service);
        Nested=FolderChangeText.Nested(info, service);
        OnPropertyChanged(string.Empty); // Everything, which is no edit of Outcome.
    }
}
