using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using PathNames = SyncShark.Core.Contracts.PathNames;
using RenameOutcome = SyncShark.Core.Contracts.RenameOutcome;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>One previewed rename: its target, its editable new name and why it is not renamed, if so.</summary>
public sealed class RenameRow(RenameLine line, RenameForm form, bool edited) : ObservableObject
{
    private string newName = line.NewName ?? string.Empty;
    internal RenameLine Line => line with { NewName = newName };
    internal bool Edited { get; private set; } = edited;
    public string Target => line.Target ?? line.Path;
    public string NewName { get => newName; set { if (SetProperty(ref newName, value)) { Edited = true; OnPropertyChanged(nameof(Status)); form.Edited(); } } }
    /// <summary>The check the Desktop makes as the user types, before anything is sent.</summary>
    internal string? Local => newName.Length == 0 ? DesktopText.Get("RenameEmpty") : newName.Contains(PathNames.PathSeparator[0]) ? DesktopText.Get("RenameSlash") : null;
    internal bool Admitted => line.Outcome == null && line.Target != null && Local == null;
    public bool Clash => line.Outcome == NoticeActionResult.Word(RenameOutcome.Clash);
    /// <summary>Why this line is not renamed, or null when it will be.</summary>
    public string? Status => Local ?? (line.Outcome == NoticeActionResult.Changed ? DesktopText.Get("NoticeChanged") : line.Outcome is { } word ? RenameForm.OutcomeText(word) : null);
}
