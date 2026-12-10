using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

public enum PairPhase { Idle, Observing, Repairing, Acting, DiskFull }
