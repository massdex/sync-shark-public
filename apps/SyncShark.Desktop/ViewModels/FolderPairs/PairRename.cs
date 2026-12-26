using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Renames a pair from its card: whose name box is open, the name typed there and the one rename being sent for a card.</summary>
internal sealed class PairRename(PairsViewModel page,IStructuredHost host,IDialogService dialogs)
{
    // The card whose name box is open.
    private PairRow? open;
    /// <summary>The card a typed name belongs to: the one whose name box is open, else the open card.</summary>
    internal PairRow? Row => open ?? page.SelectedRow;
    /// <summary>The name typed for that card, else the name it has.</summary>
    internal string Draft { get => Row?.PendingName ?? (open?.Facts ?? page.Selected)?.Definition.Name ?? ""; set { if(Row is {} row && row.PendingName!=value) { row.PendingName=value; page.NameChanged(); } } }
    /// <summary>Opens a card's name box and closes the one that was open; null only closes it.</summary>
    internal void Open(PairRow? row) {
        if (open != null) open.IsRenaming = false;
        open = row; if (row != null) row.IsRenaming = true;
        page.NameChanged();
    }
    /// <summary>Closes the name box of a card that is no longer listed.</summary>
    internal void CloseUnlisted() { if(open!=null && !page.Pairs.Contains(open)) Open(null); }
    // A saved pair is renamed at once; a new pair keeps its name until Save creates it; an empty or unchanged name reverts. False while the typed name is still unsaved.
    // Focus loss and Save both commit the name, so a rename already being sent for the card is awaited, never sent again.
    internal Task<bool> Commit(PairRow row) {
        if (row.NameSend is {} sending) return sending;
        var run = Send(row); if (!run.IsCompleted) row.NameSend = run;
        return run;
    }
    private async Task<bool> Send(PairRow row) { try {
        var p = row.Facts; var name = row.PendingName ?? p.Definition.Name;
        if (PairDraft.IsUnsaved(p.Definition) && !string.IsNullOrWhiteSpace(name)) page.Define(p.Definition with {Name=name});
        if (PairDraft.IsUnsaved(p.Definition) || string.IsNullOrWhiteSpace(name) || name == p.Definition.Name) { Drop(row); return true; }
        var result = await host.Call(HostMethods.For<PairUpdate>(),new PairUpdate(p.Definition.Id,Name:name));
        page.ErrorMessage = HostOutcomeText.Failure(p.Definition.Name,result);
        if (!result.IsOk() || ApiExchange.Optional<PairDef>(result) is not {} saved) {
            if (open == row) Open(null);
            if (row.PendingName == name && page.Pairs.Contains(row) && HostOutcomeText.TryAgain(result,dialogs)) return await Send(row);
            return false;
        }
        row.Facts = row.Facts with { Definition = saved };
        page.ShowSaved(saved);
        if (row.PendingName == name) Drop(row); else page.NameChanged();
        return row.PendingName == null;
    } finally { row.NameSend = null; } }
    /// <summary>Drops the card's typed name and closes its name box.</summary>
    internal void Drop(PairRow row) { row.PendingName = null; if (open == row) Open(null); page.NameChanged(); }
}
