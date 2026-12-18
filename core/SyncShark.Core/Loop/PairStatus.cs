using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

public sealed record PairStatus(string PairId, PairPhase Phase, long Dirty, long Failed, DateTimeOffset? LastRepairEnd, bool ObservationAttached = false, bool CanCancelRepair = false);
