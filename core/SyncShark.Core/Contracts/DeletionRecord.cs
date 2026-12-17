namespace SyncShark.Core.Contracts;

/// <summary>Deletion history for a remote path; the time and previous content hash may be unavailable.</summary>
public sealed record DeletionRecord(bool IsDeleted, DateTimeOffset? DeletedAt, string? LastHash);
