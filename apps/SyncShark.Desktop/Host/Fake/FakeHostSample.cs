using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>The neutral sample data one fake host starts with.</summary>
internal sealed record FakeHostSample(
    List<FakePairState> Pairs,
    Dictionary<string, FakeRunState> Runs);
