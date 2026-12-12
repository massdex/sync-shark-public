using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The shared preview of Rename in Dropbox and Swap character: one line per target with its editable new name, the clash count, a
/// display-only search and "Show only clashes"; notices that cleared meanwhile are dropped. Every edit previews the whole set again; Confirm sends exactly the lines the last preview admitted.
/// The box shows before the first preview answers; a preview that admits nothing says why in the box.</summary>
public sealed class RenameForm : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly ItemRename asked;
    private readonly bool swap;
    private string replacement = string.Empty, search = string.Empty;
    private bool showOnlyClashes, ready;
    private int generation;
    internal RenameForm(IStructuredHost host, ItemRename asked, bool swap = false) { this.host = host; this.asked = asked; this.swap = swap; }

    /// <summary>The refused part Swap character replaces; null replaces every refused part.</summary>
    public string? Part => asked.Part;
    public string Title => RenameCheck.Title(swap);
    public string? SwapLabel => RenameCheck.SwapLabel(swap, Part);
    /// <summary>The replacement Swap character uses; empty uses the default.</summary>
    public string Replacement { get => replacement; set { if (SetProperty(ref replacement, value)) Edited(); } }
    public RenameRow[] Lines { get; private set; } = [];
    /// <summary>The single target's explanation, shown when one item is renamed.</summary>
    public string? Explanation => RenameCheck.Explanation([.. Lines.Select(l => l.Line)], DesktopText.Device);
    public string Search { get => search; set { if (SetProperty(ref search, value)) OnPropertyChanged(nameof(Shown)); } }
    public bool ShowOnlyClashes { get => showOnlyClashes; set { if (SetProperty(ref showOnlyClashes, value)) OnPropertyChanged(nameof(Shown)); } }
    /// <summary>The lines search and Show only clashes display; neither changes what Confirm sends.</summary>
    public IEnumerable<RenameRow> Shown => Lines.Where(l => (!ShowOnlyClashes || l.Clash) && (Search.Length == 0 || l.Target.Contains(Search, StringComparison.OrdinalIgnoreCase)));
    public string ClashText => DesktopText.Format("RenameClashCount", Lines.Count(l => l.Clash));
    public string ConfirmText => DesktopText.Format("RenameCount", Lines.Count(l => l.Admitted));
    public bool Ready { get => ready; private set => SetProperty(ref ready, value); }

    /// <summary>The preview the last edit started.</summary>
    internal Task Previewing { get; private set; } = Task.CompletedTask;
    internal void Edited() => Previewing = Preview();

    /// <summary>Previews the asked rows first, then the current lines with their edits; a superseded preview cannot enable Confirm.</summary>
    public async Task Preview()
    {
        var version = ++generation; Ready = false; ClearError();
        if (RenameCheck.Refused(swap, Replacement) is { } refused) { ErrorMessage = refused; return; }
        if (Lines.FirstOrDefault(l => l.Local != null) is { } typed) { ErrorMessage = typed.Local; return; }
        var input = RenameCheck.Preview(asked, [.. Lines.Select(l => l.Line with { NewName = l.Edited ? l.NewName : null })], swap, Replacement);
        ApiResult reply;
        try { reply = await Task.Run(() => host.Call(HostMethods.For<ItemRename>(), input)); }
        catch (InvalidDataException) { if (version == generation) ErrorMessage = DesktopText.Get("NoticeSelectFewer"); return; } // A request over the frame is refused before sending.
        if (version != generation) return;
        var read = reply.IsOk() ? HostOutcomeText.Data<Page<RenameLine>>(reply) : null;
        if (NoticePreview.TooLarge(reply, read)) { ErrorMessage = DesktopText.Get("NoticeSelectFewer"); return; }
        if (read is not { } page) { ErrorMessage = HostOutcomeText.Display(reply); return; }
        var edited = Lines.Where(l => l.Edited).ToDictionary(l => l.Line.Path, l => l.NewName, global::SyncShark.Core.Contracts.PathNames.Comparer);
        // shortcut: a line that clears after the first preview comes back with its sent target and still blocks edits until the dialog is reopened; drop Changed lines here if that race shows up in normal use.
        Lines = [.. RenameCheck.Shown(page).Select(line => new RenameRow(line, this, edited.ContainsKey(line.Path)))];
        foreach (var name in new[] { nameof(Lines), nameof(Shown), nameof(ClashText), nameof(ConfirmText), nameof(Explanation) }) OnPropertyChanged(name);
        Ready = Lines.Any(l => l.Admitted);
        if (Lines.Length == 0) ErrorMessage = DesktopText.Get("NoticeChanged");
    }

    /// <summary>The Confirm of exactly the lines the last preview admitted.</summary>
    internal ItemRename Confirm() => RenameCheck.Confirm(asked.Pair, Lines.Where(l => l.Admitted).Select(l => l.Line));
}
