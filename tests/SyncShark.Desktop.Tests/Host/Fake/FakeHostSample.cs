namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>The neutral sample data one fake host starts with, in the shapes the host serves.</summary>
internal sealed record FakeHostSample(
    IReadOnlyList<(PairInfo Pair, string AccountName, ItemInfo[] Notices)> Pairs,
    IReadOnlyList<FakeRunState> Runs);
