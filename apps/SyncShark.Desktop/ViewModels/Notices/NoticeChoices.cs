using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The Notices filter's click options over the shared <see cref="NoticeFilter"/>, which owns what they choose.</summary>
public sealed class NoticeChoices(Action changed) : ObservableObject
{
    internal NoticeFilter Filter { get; } = new();
    public IReadOnlyList<ActivityChoice> Reasons { get; private set; } = [];
    public IReadOnlyList<ActivityChoice> Characters { get; private set; } = [];
    public bool HasCharacters => Characters.Count != 0;

    internal void Clear() { Filter.Clear(); Rebuild(); }

    /// <summary>Shows the host's reason and character summaries; see <see cref="NoticeFilter.Show"/>.</summary>
    internal void Show(ItemInfo[] reasonRows, ItemInfo[] partRows) { Filter.Show(reasonRows, partRows); Rebuild(); }

    private void Rebuild()
    {
        Reasons = Options(Filter.Reasons, row => NoticeFilter.ReasonLabel(row, Text.DesktopText.Device, Text.DesktopText.Bin), Filter.Reason, Filter.ChooseReason);
        Characters = Options(Filter.Characters, NoticeFilter.PartLabel, Filter.Part, Filter.ChoosePart);
        OnPropertyChanged(nameof(Reasons)); OnPropertyChanged(nameof(Characters)); OnPropertyChanged(nameof(HasCharacters));
    }

    // One option per summary with its count, all with the notice icon; choosing one unchooses the others, and unticking the chosen one chooses none.
    private ActivityChoice[] Options(IReadOnlyList<ItemInfo> rows, Func<ItemInfo, string> label, string? chosen, Action<string?> choose) =>
        [.. rows.Select(row => new ActivityChoice(label(row), "attention", on => {
            choose(on ? row.Code : null);
            Rebuild();
            changed();
        }, chosen == row.Code))];
}
