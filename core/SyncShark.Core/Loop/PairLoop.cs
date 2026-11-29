using SyncShark.Core.Contracts;
using SyncShark.Core.Store;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Loop;

public enum PairPhase { Idle, Observing, Repairing, Acting, Stopped }

public sealed record PairStatus(string PairId, PairPhase Phase, long Dirty, long Failed, DateTimeOffset? LastRepairEnd);

public sealed class PairLoop
{
    public PairLoop(PairDef pair, Db db, VolumeFeed volume, IRemoteReader reader, IRemoteWriter writer, EngineSettings settings, ILog log, TimeProvider clock) => throw new NotImplementedException();
    public PairStatus Status => throw new NotImplementedException();
    public void RequestRepair(string? rangeKey = null) => throw new NotImplementedException();
    public Task UpdateRulesAsync(PairRules rules, string rangeKey, CancellationToken ct) => throw new NotImplementedException();
    public Task RunAsync(CancellationToken ct) => throw new NotImplementedException();
}
