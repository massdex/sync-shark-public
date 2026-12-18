using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>One listed issue or restore marker, with the observed kind for its row action.</summary>
public sealed record Notice(string PairId, string? Path, string Error, string? Argument, int Tries, long NextTryMs, ItemRow? Item = null, bool IsFolder = false);
