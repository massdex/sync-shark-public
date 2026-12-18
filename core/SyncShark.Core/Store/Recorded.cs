using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed record Recorded(ItemRow Read, RecordKind Kind, LocalFacts? Local, RemoteFacts? Remote, string? NewPath, string? Note, long NextTryMs, ItemRow? Other = null, bool Again = false);
