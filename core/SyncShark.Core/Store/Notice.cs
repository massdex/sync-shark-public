using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed record Notice(string PairId, string? Path, string Error, string? Argument, int Tries, long NextTryMs, ItemRow? Item = null);
