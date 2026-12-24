using SyncShark.Core.Loop;

namespace SyncShark.Host;

/// <summary>Holds each pair folder's registration with Windows: its online-only files, their pins and its icon.</summary>
internal sealed class PairRoots(Host host, Func<PairDef, PairLoop> entry, Func<bool> starting)
{
    private readonly Dictionary<string, SyncRoot> roots = [];
    internal SyncRoot GetOrCreate(PairDef pair)
    {
        if (!roots.TryGetValue(pair.Id, out var binding)) roots.Add(pair.Id, binding = new(pair, new Host.DiagnosticLog(host,pair.Id)));
        return binding;
    }
    internal SyncRoot For(PairDef pair)
    {
        if (!roots.ContainsKey(pair.Id)) entry(pair);
        return roots[pair.Id];
    }
    internal void Remove(string id)
    {
        if (roots.Remove(id, out var root)) root.Disconnect();
    }
    internal void DisconnectAll()
    {
        foreach (var root in roots.Values) root.Disconnect();
    }
    internal void RefreshIcon(PairDef pair)
    {
        try {
            if (roots.TryGetValue(pair.Id, out var root)) root.RefreshIcon(pair);
            else SyncRoot.RefreshRegistration(pair, starting() && pair.Rules.Paused ? () => For(pair).Connect() : null);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            new Host.DiagnosticLog().Line(RunLog.FailureTag(e)); // Shell presentation is best-effort; the saved pair is authoritative.
        }
    }
    internal void Pin(PairDef pair, string rel, bool pinned)
    {
        rel = PathNames.NormalizeRelative(rel);
        if (pair.Rules.ExcludedPaths().Covers(PathNames.Key(rel))) throw new InvalidDataException(Text.Get(TextKey.OnlineOnlyPathExcluded, (TextArg.Path, rel)));
        if (SyncRoot.Binding(pair) != true) throw new InvalidDataException(Text.Get(TextKey.OnlineOnlyNotEligible));
#if WINDOWS
        For(pair).Entry.Pin(rel, pinned);
#endif
    }
    internal static bool BoundIfAvailable(PairDef pair)
    {
        try { return SyncRoot.Binding(pair) == true; }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { return false; } // missing root folder or drive
    }
}
