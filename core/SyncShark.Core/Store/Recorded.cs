using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>An applied result; Recovery identifies the retained file relative to its private entry.</summary>
public sealed record Recorded(ItemRow Read, RecordKind Kind, LocalFacts? Local, RemoteFacts? Remote, string? NewPath, string? Note, long NextTryMs, ItemRow? Other = null, bool Again = false,
    (string Entry, string Path)? Recovery = null);
