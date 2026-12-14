using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed record DirtyKey(string Key, long NextTryMs, bool Ignored);
