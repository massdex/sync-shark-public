using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

public sealed record RepairResult(bool LocalComplete, bool RemoteComplete, int MarkedDirty, JournalPosition LocalStart, string RemoteStart);
