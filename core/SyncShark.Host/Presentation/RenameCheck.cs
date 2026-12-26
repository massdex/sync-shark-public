using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// Rename in Dropbox and Swap character: their words, the check of a typed new name, what each previewed line says and whether it is
/// renamed, and the Preview and Confirm requests. Every edit previews the whole set again; Confirm sends exactly the lines the last preview admitted.
/// </summary>
public static class RenameCheck
{
    /// <summary>The text of a refused part: the character itself, or the name of a final dot, final space or reserved name.</summary>
    public static string PartText(string part) => part switch {
        WindowsNames.EndsWithDot => ClientText.Get(ClientKey.PartEndsWithDot), WindowsNames.EndsWithSpace => ClientText.Get(ClientKey.PartEndsWithSpace),
        WindowsNames.ReservedName => ClientText.Get(ClientKey.PartReservedName), _ => ClientText.Format(ClientKey.PartCharacter, part) };

    /// <summary>The text of a rename outcome word.</summary>
    public static string OutcomeText(string word) =>
        Enum.GetValues<RenameOutcome>().Where(o => NoticeActionResult.Word(o) == word).Select(o => ClientText.Format("Rename" + o, DeviceWords.Os)).FirstOrDefault() ?? word;

    /// <summary>The box's title.</summary>
    public static string Title(bool swap) => ClientText.Get(swap ? ClientKey.SwapCharacter : ClientKey.RenameTitle);

    /// <summary>What Swap replaces: the chosen part, or every refused part; none for Rename.</summary>
    public static string? SwapLabel(bool swap, string? part) => !swap ? null : part is { } chosen ? ClientText.Format(ClientKey.SwapReplace, PartText(chosen)) : ClientText.Get(ClientKey.SwapReplaceAll);

    /// <summary>Why the typed replacement cannot be used, or null.</summary>
    public static string? Refused(bool swap, string replacement) => swap && WindowsNames.RefusedCharacter(replacement) is { } refused ? ClientText.Format(ClientKey.SwapRefused, refused) : null;

    /// <summary>The check the client makes as the user types, before anything is sent.</summary>
    public static string? Local(string newName) => newName.Length == 0 ? ClientText.Get(ClientKey.RenameEmpty) : newName.Contains(PathNames.PathSeparator[0]) ? ClientText.Get(ClientKey.RenameSlash) : null;

    /// <summary>Whether a previewed line with this new name is renamed on Confirm.</summary>
    public static bool Admitted(RenameLine line, string newName) => line.Outcome == null && line.Target != null && Local(newName) == null;

    /// <summary>Whether the line's new name clashes with another name.</summary>
    public static bool Clash(RenameLine line) => line.Outcome == NoticeActionResult.Word(RenameOutcome.Clash);

    /// <summary>Why this line is not renamed, or null when it will be.</summary>
    public static string? Status(RenameLine line, string newName) =>
        Local(newName) ?? (line.Outcome == NoticeActionResult.Changed ? ClientText.Get(ClientKey.NoticeChanged) : line.Outcome is { } word ? OutcomeText(word) : null);

    /// <summary>The single target's explanation, when one item is renamed; <paramref name="device"/> is the client's word for its own side.</summary>
    public static string? Explanation(IReadOnlyList<RenameLine> lines, string device) => lines is [{ } one] ? ClientText.Format(ClientKey.RenameExplain, PathNames.Name(one.Target ?? one.Path), device, DeviceWords.Os) : null;

    /// <summary>
    /// The preview of the asked rows first, then of the current <paramref name="lines"/> (NewName null where the user did not edit it);
    /// Swap sends a typed replacement, else the host's default.
    /// </summary>
    public static ItemRename Preview(ItemRename asked, IReadOnlyList<RenameLine> lines, bool swap, string replacement) =>
        (lines.Count == 0 ? asked : asked with { Rows = [.. lines.Select(l => l with { Outcome = null })], GroupBy = null, Group = null, Search = null })
            with { Replacement = swap && replacement.Length != 0 ? replacement : null };

    /// <summary>The previewed lines to show: a line with no target is a notice that has since cleared, so it is left out.</summary>
    public static RenameLine[] Shown(Page<RenameLine> preview) => [.. preview.Items.Where(line => line.Target != null)];

    /// <summary>The Confirm of exactly the admitted lines.</summary>
    public static ItemRename Confirm(string pair, IEnumerable<RenameLine> admitted) => new(pair, [.. admitted.Select(l => l with { Outcome = null })]);
}
