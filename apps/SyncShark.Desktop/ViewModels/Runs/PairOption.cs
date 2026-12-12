namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>One pair in a page's pair picker.</summary>
public sealed record PairOption(string PairId, string Name, bool HasFixtureData)
{
    internal static PairOption All { get; } = new(string.Empty,Text.DesktopText.Get("ActivityAllPairs"),false);

    /// <summary>Keeps the existing picker items when their ids, labels and order have not changed.</summary>
    internal static IReadOnlyList<PairOption> For(IReadOnlyList<PairOption> current,IReadOnlyCollection<PairInfo> pairs,string? selectedId,bool includeAll=false)
    {
        var real=current.Where(o=>o!=All);
        if(current.Contains(All)==(includeAll && pairs.Count!=0) && real.Select(o=>(o.PairId,o.Name)).SequenceEqual(pairs.Select(p=>(p.Definition.Id,p.Definition.Name)))) return current;
        var choices=pairs.Select(p=>new PairOption(p.Definition.Id,p.Definition.Name,false));
        var options=(includeAll && pairs.Count!=0 ? choices.Prepend(All) : choices).ToArray();
        // A status refresh replaces the rows, so carry the selection into the new WPF view by id.
        System.Windows.Data.CollectionViewSource.GetDefaultView(options).MoveCurrentToPosition(Array.FindIndex(options,p=>p.PairId==selectedId));
        return options;
    }
}
