using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>One host group row (one notice reason) and, while it is expanded, the one page of its rows that the page shows.</summary>
public sealed class NoticeGroup(NoticeTarget target, NoticesViewModel actions) : ObservableObject
{
    private readonly HashSet<string> ticked = new(StringComparer.Ordinal);
    /// <summary>The host group row: its reason as Code, its count and its actions.</summary>
    public NoticeTarget Target { get; } = target;
    public NoticesViewModel Actions { get; } = actions;
    /// <summary>The shown page of this group's rows; empty while collapsed.</summary>
    public NoticeRow[] Members { get; private set; } = [];
    /// <summary>Where the page after the shown one starts, or null on the last page.</summary>
    public string? Next { get; private set; }
    internal string Key => Target.Item.Code!;
    public string Title => Part is { } part ? DesktopText.Format("NoticeCharacterGroupTitle", Target.Item.Count, RenameForm.PartText(part)) : DesktopText.Format("NoticeGroupTitle", Target.Item.Count, Target.Item.Text);
    /// <summary>The refused part a Character group holds, or null for a reason group.</summary>
    internal string? Part => Actions.GroupBy == ItemList.ByCharacter && global::SyncShark.Core.Contracts.PathNames.IsWindowsPart(Key) ? Key : null;
    public string Subtitle => Target.PairName;
    public bool Expanded => Actions.IsExpanded(this);
    public bool CanRetry => NoticesViewModel.CanRetry(Target);
    public bool CanIgnore => NoticesViewModel.CanIgnore(Target);
    public bool CanRestore => NoticesViewModel.CanRestore(Target);
    public bool CanExclude => NoticesViewModel.Allows(Target, "exclude");
    public bool CanKeepDropboxOnly => NoticesViewModel.Allows(Target, "keepDropboxOnly");
    public bool CanKeepNotSynced => NoticesViewModel.Allows(Target, "keepNotSynced");
    public bool CanRename => NoticesViewModel.Allows(Target, "rename");
    public bool CanSwap => NoticesViewModel.Allows(Target, "swap");
    public string RetryLabel => Label("NoticeRetryTicked", "NoticeRetryAll");
    public string IgnoreLabel => Label("NoticeIgnoreTicked", "NoticeIgnoreAll");
    public string RestoreLabel => Label("NoticeUnhideTicked", "NoticeUnhideAll");
    internal NoticeTarget[] Ticked => [.. Members.Where(m => IsTicked(m)).Select(m => m.Target)];

    internal bool IsTicked(NoticeRow row) => row.Target.Item.Path is {} path && ticked.Contains(path);
    internal void Tick(NoticeRow row, bool value)
    {
        if (row.Target.Item.Path is not {} path || (value ? !ticked.Add(path) : !ticked.Remove(path))) return;
        OnPropertyChanged(nameof(RetryLabel)); OnPropertyChanged(nameof(IgnoreLabel)); OnPropertyChanged(nameof(RestoreLabel));
    }

    /// <summary>Replaces the shown page; ticks belong to its rows, so only kept ticks on rows of the new page remain.</summary>
    internal void Show(IEnumerable<NoticeRow> members, string? next, IEnumerable<string>? keep = null)
    {
        Members = [.. members]; Next = next;
        ticked.Clear(); ticked.UnionWith(Members.Select(m => m.Target.Item.Path).OfType<string>().Intersect(keep ?? []));
        foreach (var name in new[] { nameof(Members), nameof(Next), nameof(Expanded), nameof(RetryLabel), nameof(IgnoreLabel), nameof(RestoreLabel) }) OnPropertyChanged(name);
    }
    internal IEnumerable<string> TickedPaths => ticked;

    private string Label(string someKey, string allKey) => Ticked.Length is var n and not 0 ? DesktopText.Format(someKey, n) : DesktopText.Format(allKey, Target.Item.Count);
}
