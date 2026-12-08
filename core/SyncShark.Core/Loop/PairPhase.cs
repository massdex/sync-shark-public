using SyncShark.Core.Contracts;
using SyncShark.Core.Store;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Loop;

public enum PairPhase { Idle, Observing, Repairing, Acting, DiskFull }
