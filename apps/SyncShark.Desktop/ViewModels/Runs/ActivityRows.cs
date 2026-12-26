using System.Collections.ObjectModel;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>The rows an Activity list shows, changed in place so the list keeps its selection and scroll position.</summary>
internal sealed class ActivityRows(Func<HistoryRow,PairInfo?,RunLineRowViewModel> create)
{
    internal ObservableCollection<RunLineRowViewModel> Shown { get; } = [];

    internal void Update(HistoryRow[] display, IReadOnlyCollection<PairInfo> pairs)
    {
        var facts = pairs.ToDictionary(p => p.Definition.Id);
        string Name(HistoryRow row) => facts.GetValueOrDefault(row.Line.Pair!)?.Definition.Name ?? row.PairName;
        var current = display.ToDictionary(r => r.Line.DisplayKey);
        for (int i = Shown.Count - 1; i >= 0; i--) {
            var old = Shown[i];
            if (!current.TryGetValue(old.Line.DisplayKey, out var row) || old.Run != row.Run || old.PairName != Name(row))
                Shown.RemoveAt(i);
        }
        var kept = Shown.ToDictionary(row => row.Line.DisplayKey);
        DateTime? day = null;
        for (int i = 0; i < display.Length; i++) {
            var row = display[i];
            if (kept.TryGetValue(row.Line.DisplayKey, out var shown)) {
                shown.UpdateProgress(row.Line);
                var from = i; // The rows before this one are in place.
                while (Shown[from] != shown) from++;
                if (from != i) Shown.Move(from, i);
            } else Shown.Insert(i, shown = create(row with { PairName = Name(row) }, facts.GetValueOrDefault(row.Line.Pair!)));
            shown.Heading = day != shown.Day ? shown.Day : null;
            day = shown.Day;
        }
    }
}
