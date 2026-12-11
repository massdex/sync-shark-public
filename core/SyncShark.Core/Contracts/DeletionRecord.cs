namespace SyncShark.Core.Contracts;

public sealed record DeletionRecord(bool IsDeleted, DateTimeOffset? DeletedAt, string? LastHash);
