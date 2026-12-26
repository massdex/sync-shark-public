using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The Notices filter: one choice per notice reason the host counts and, when the chosen reason's names hold more than one
/// character Windows cannot use, one per character. At most one reason and one character are chosen; none chosen means all. The search
/// narrows the list, the counts and every set action alike.
/// </summary>
public sealed class NoticeFilter
{
    private ItemInfo[] reasons = [], parts = [];
    private string? reason, part;

    /// <summary>Both local and remote root mismatches can be confirmed by the user.</summary>
    public static bool OffersRootChoices(string? code) => code is nameof(TextKey.FailRootChanged) or nameof(TextKey.RootLocalIdentityChanged);

    /// <summary>Only a visible pair-level root change offers Keep roots and Reset roots, never a file or a batch.</summary>
    public static bool OffersRootChoices(ItemInfo item, bool hidden) =>
        !hidden && item is { Path: null, Count: null } && OffersRootChoices(item.Code);

    /// <summary>The reason summaries listed as choices.</summary>
    public IReadOnlyList<ItemInfo> Reasons => reasons;
    /// <summary>The character summaries listed as choices; empty unless the chosen reason holds more than one.</summary>
    public IReadOnlyList<ItemInfo> Characters => parts;
    public string? Reason => reason;
    public string? Part => part;
    public bool Active => reason != null;
    /// <summary>The host summaries of the filtered set: the chosen character's, the chosen reason's, or every reason's.</summary>
    public ItemInfo[] Scope => [.. Chosen(reasons, parts, row => row)];
    /// <summary>The rows of the filtered set among reason and character rows that each hold a host summary.</summary>
    public IEnumerable<T> Chosen<T>(IEnumerable<T> reasonRows, IEnumerable<T> partRows, Func<T, ItemInfo> summary) =>
        (part == null ? reasonRows : partRows).Where(row => Group == null || summary(row).Code == Group);
    /// <summary>How the host lists the filtered set: by character, by reason, or not grouped.</summary>
    public string? GroupBy => part != null ? ItemList.ByCharacter : reason != null ? ItemList.ByReason : null;
    public string? Group => part ?? reason;
    /// <summary>Whether the page reads the character summary: only the invalid-name reason has characters.</summary>
    public bool ReadsCharacters => reason == nameof(TextKey.FailNameForbidden);

    /// <summary>Chooses none.</summary>
    public void Clear() { reason = part = null; Show([], []); }

    /// <summary>Chooses a reason, or none; a new reason drops the character choice and list.</summary>
    public void ChooseReason(string? code) { reason = code; part = null; parts = []; }

    /// <summary>Chooses a character of the chosen reason, or none.</summary>
    public void ChoosePart(string? code) => part = code;

    /// <summary>Shows the host's reason and character summaries. A chosen reason or character stays chosen when the host lists none of it:
    /// the user's filter is the choice, not the counts, so it is listed with count 0 and no actions, leaving an empty set no bulk action allows.</summary>
    public void Show(ItemInfo[] reasonRows, ItemInfo[] partRows)
    {
        reasons = Keep(reasonRows, reason); parts = part != null || partRows.Length > 1 ? Keep(partRows, part) : [];
    }

    private static ItemInfo[] Keep(ItemInfo[] rows, string? chosen) =>
        chosen == null || rows.Any(r => r.Code == chosen) ? rows : [.. rows, new ItemInfo(null, chosen, Count: 0)];

    /// <summary>A reason choice's words: its short label, given the client's device word, else the host's text, with its count.</summary>
    public static string ReasonLabel(ItemInfo row, string device) =>
        ClientText.Format(ClientKey.NoticeChoice, RunEventText.ShortReason(row.Code, device) ?? row.Text ?? row.Code!, row.Count);

    /// <summary>A character choice's words with its count.</summary>
    public static string PartLabel(ItemInfo row) => ClientText.Format(ClientKey.NoticeChoice, RenameCheck.PartText(row.Code!), row.Count);

    /// <summary>The character summaries of refused Windows parts only.</summary>
    public static ItemInfo[] WindowsParts(IEnumerable<ItemInfo> rows) => [.. rows.Where(p => p.Code is {} code && WindowsNames.IsWindowsPart(code))];

    /// <summary>The reason summary (counts and actions per reason) of the shown or ignored notices.</summary>
    public static ItemList Summary(string pair, bool hidden, string? search) => new(pair, View(hidden), GroupBy: ItemList.ByReason, Search: search);

    /// <summary>The character summary of the shown or ignored notices.</summary>
    public static ItemList CharacterSummary(string pair, bool hidden, string? search) => new(pair, View(hidden), GroupBy: ItemList.ByCharacter, Search: search);

    /// <summary>One page of the filtered list from <paramref name="after"/>.</summary>
    public ItemList Page(string pair, bool hidden, string? after, string? search) => new(pair, View(hidden), after, GroupBy: GroupBy, Group: Group, Search: search);

    /// <summary>The first page of one summary of the filtered set, as a set action walks it.</summary>
    public ItemList SetPage(string pair, bool hidden, ItemInfo summary, string? search) => new(pair, View(hidden), GroupBy: SetGroupBy, Group: summary.Code, Search: search);

    /// <summary>The Save preview of one summary of the filtered set.</summary>
    public SetExclusion SetPreview(string pair, ItemInfo summary, string state, string? search) => new(pair, [], true, SetGroupBy, summary.Code, state, search);

    /// <summary>The rename or swap preview of one summary of the filtered set; Swap carries the chosen character, or none for every one.</summary>
    public ItemRename SetRename(string pair, ItemInfo summary, bool swap, string? search) => new(pair, [], true, SetGroupBy, summary.Code, Part: swap ? part : null, Search: search);

    /// <summary>The reason a set Save sends with its rows: a character summary's code is the character; its rows hold the chosen reason.</summary>
    public string Notice(ItemInfo summary) => reason ?? summary.Code!;

    private string SetGroupBy => GroupBy ?? ItemList.ByReason;

    private static string View(bool hidden) => hidden ? ItemList.Ignored : ItemList.Notices;
}
