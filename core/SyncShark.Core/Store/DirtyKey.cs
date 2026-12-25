namespace SyncShark.Core.Store;

/// <summary>One item with work outstanding, when it is next tried and whether its notice is ignored.</summary>
public sealed record DirtyKey(string Key, long NextTryMs, bool Ignored);
