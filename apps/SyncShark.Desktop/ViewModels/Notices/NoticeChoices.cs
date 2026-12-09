using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The Notices filter's click options: one per notice reason the host counts and, when the chosen reason's names hold more than one
/// character Windows cannot use, one per character. At most one reason and one character are chosen; none chosen means all.</summary>
public sealed class NoticeChoices(Action changed) : ObservableObject
{
    private const string NoticeShort = nameof(NoticeShort);
    private const string NoticeChoice = nameof(NoticeChoice);
    private ItemInfo[] reasons = [], parts = [];
    private string? reason, part;
    public IReadOnlyList<ActivityChoice> Reasons { get; private set; } = [];
    public IReadOnlyList<ActivityChoice> Characters { get; private set; } = [];
    public bool HasCharacters => Characters.Count != 0;
    internal string? Reason => reason;
    internal string? Part => part;
    internal bool Active => reason != null;
    /// <summary>The host summaries of the filtered set: the chosen character's, the chosen reason's, or every reason's.</summary>
    internal ItemInfo[] Scope => part != null ? [.. parts.Where(p => p.Code == part)] : reason != null ? [.. reasons.Where(r => r.Code == reason)] : reasons;
    /// <summary>How the host lists the filtered set: by character, by reason, or not grouped.</summary>
    internal string? GroupBy => part != null ? ItemList.ByCharacter : reason != null ? ItemList.ByReason : null;
    internal string? Group => part ?? reason;

    internal void Clear() { reason = part = null; Show([], []); }

    /// <summary>Shows the host's reason and character summaries. A chosen reason or character stays chosen when the host lists none of it:
    /// the user's filter is the choice, not the counts, so it is listed with count 0 and no actions, leaving an empty set no bulk action allows.</summary>
    internal void Show(ItemInfo[] reasonRows, ItemInfo[] partRows)
    {
        reasons = Keep(reasonRows, reason); parts = part != null || partRows.Length > 1 ? Keep(partRows, part) : [];
        Rebuild();
    }

    private static ItemInfo[] Keep(ItemInfo[] rows, string? chosen) =>
        chosen == null || rows.Any(r => r.Code == chosen) ? rows : [.. rows, new ItemInfo(null, chosen, Count: 0)];

    private void Rebuild()
    {
        Reasons = Options(reasons, r => DesktopText.Find(NoticeShort + r.Code) ?? r.Text ?? r.Code!, reason, value => { reason = value; part = null; parts = []; });
        Characters = Options(parts, p => RenameForm.PartText(p.Code!), part, value => part = value);
        OnPropertyChanged(nameof(Reasons)); OnPropertyChanged(nameof(Characters)); OnPropertyChanged(nameof(HasCharacters));
    }

    // One option per summary with its count, all with the notice icon; choosing one unchooses the others, and unticking the chosen one chooses none.
    private ActivityChoice[] Options(ItemInfo[] rows, Func<ItemInfo, string> label, string? chosen, Action<string?> choose) =>
        [.. rows.Select(row => new ActivityChoice(DesktopText.Format(NoticeChoice, label(row), row.Count), "attention", on => {
            choose(on ? row.Code : null);
            Rebuild();
            changed();
        }, chosen == row.Code))];
}
