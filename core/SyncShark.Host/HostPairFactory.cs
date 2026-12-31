using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Host;

internal static class HostPairFactory
{
    internal static PairLoop Entry(Host host, PairDef pair, Dictionary<string, ILocalObserver> feeds,
        Func<string, IObservedStore, ILocalObserver> observe, Func<PairDef, SyncRoot> getOrCreateBinding, Func<bool> eligible, Action activity)
    {
        // While the way to the folder is broken this can be the reader of another drive; the session that opens the folder asks again.
        ILocalObserver Feed()
        {
            var root = Path.GetPathRoot(SyncRoot.Physical(pair.LocalRoot))!;
            lock (feeds) {
                if (!feeds.TryGetValue(root, out var feed)) {
                    feeds.Add(root, feed = observe(root, host.Store!.Observed));
                    // It serves every pair of the drive, so it takes nothing along from the pair whose session starts it, such as its log.
                    using (ExecutionContext.SuppressFlow()) _ = feed.RunAsync(CancellationToken.None);
                }
                return feed;
            }
        }
        var binding = getOrCreateBinding(pair);
        return binding.Entry = new PairLoop(pair, host.Store!, Feed(), host.LocalFiles, host.Providers.ObserverProvider(pair, () => host.Store!.Pairs.Find(pair.Id)), host.Settings, new DiagnosticLog(host, pair.Id), host.Settings.Clock,
            () => binding.State(eligible()), binding.SetBound, () => host.Changes.Publish(true, true, pair.ConnectionId), () => host.FixWindowsNames, Cli.Shared.LogFiles.App) { ActivityChanged = activity, Observer = Feed, Before = binding.Entry };
    }
}
