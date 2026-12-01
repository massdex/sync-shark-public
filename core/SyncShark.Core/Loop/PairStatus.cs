using SyncShark.Core.Contracts;
using SyncShark.Core.Store;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Loop;

public sealed record PairStatus(string PairId, PairPhase Phase, long Dirty, long Failed, DateTimeOffset? LastRepairEnd);
