namespace SyncShark.Core.Contracts;

public sealed record Prepared(ItemRow Row, string? LocalHash, DeletionRecord? Deletion);
