using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>One previewed rename: its target, its editable new name and why it is not renamed, if so.</summary>
public sealed class RenameRow(RenameLine line, RenameForm form) : ObservableObject
{
    private string newName = line.NewName ?? string.Empty;
    internal RenameLine Line => line with { NewName = newName };
    internal bool Edited { get; private set; }
    /// <summary>Takes the line's next preview in place, so the box being typed in keeps the keyboard.</summary>
    internal void Update(RenameLine next)
    {
        line = next;
        if (!Edited) SetProperty(ref newName, next.NewName ?? string.Empty, nameof(NewName));
        OnPropertyChanged(nameof(Status));
    }
    public string Target => line.Target ?? line.Path;
    public string NewName { get => newName; set { if (SetProperty(ref newName, value)) { Edited = true; OnPropertyChanged(nameof(Status)); form.Edited(); } } }
    internal string? Local => RenameCheck.Local(newName);
    internal bool Admitted => RenameCheck.Admitted(line, newName);
    public bool Clash => RenameCheck.Clash(line);
    /// <summary>Why this line is not renamed, or null when it will be.</summary>
    public string? Status => RenameCheck.Status(line, newName);
}
