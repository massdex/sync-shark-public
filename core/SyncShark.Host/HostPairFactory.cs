using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Host;

internal static class HostPairFactory
{
    internal static PairLoop Entry(Host host, PairDef pair, ILog log, Dictionary<string, ILocalObserver> feeds,
        Func<string, IObservedStore, ILocalObserver> observe, Func<PairDef, SyncRoot> getOrCreateBinding, Func<bool> eligible, Action activity)
    {
        var root = Path.GetPathRoot(pair.LocalRoot)!;
        if (!feeds.TryGetValue(root, out var feed)) {
            feeds.Add(root, feed = observe(root, host.Store!.Observed));
            _ = feed.RunAsync(CancellationToken.None);
        }
        var binding = getOrCreateBinding(pair);
        return binding.Entry = new PairLoop(pair, host.Store!, feed, host.LocalFiles, host.Providers.ObserverProvider(pair.ConnectionId), host.Settings, log, host.Settings.Clock,
            () => binding.State(eligible()), binding.SetBound, () => host.Changed(), () => host.FixWindowsNames) { ActivityChanged = activity };
    }
}
