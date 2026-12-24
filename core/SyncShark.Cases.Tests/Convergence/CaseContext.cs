using SyncShark.Cases.Tests.TestDoubles;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>What every part of one case run shares: the row, its seed, the device and the clock.</summary>
internal sealed record CaseContext(CaseRow Row, int Seed, IDeviceFixture Pc, FakeTimeProvider Clock, CancellationToken Ct)
{
    internal bool OnlineOnly => Row.Random?.Family == RandomFamily.OnlineOnly;

    internal List<TreeEntry> Entries(RunningPair p, Side side) =>
        side == Side.Local ? Pc.Local(p.Def.LocalRoot, inFlight: true).ToList() : TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Tree;
}
