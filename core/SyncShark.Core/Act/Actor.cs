using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Core.Act;

public sealed class Actor
{
    public Actor(PairDef pair, Func<PathScope> scope, IObservedStore observed, IBaseStore store, IRemoteReader reader, IRemoteWriter writer, EngineSettings settings, ILog log, TimeProvider clock) => throw new NotImplementedException();
    public Task<(IReadOnlyList<Prepared> Ready, IReadOnlyList<ActOutcome> Recorded)> PrepareAsync(IReadOnlyList<Step> needs, CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<ActOutcome>> RunAsync(IReadOnlyList<Step> steps, bool remoteCaughtUp, CancellationToken ct) => throw new NotImplementedException();
}

public sealed record ActOutcome(string Key, RecordKind Kind, Side? Refresh);
