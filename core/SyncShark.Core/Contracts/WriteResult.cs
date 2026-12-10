namespace SyncShark.Core.Contracts;

public sealed record WriteResult(Outcome Outcome, RemoteFacts? Facts, string? Error, TimeSpan? Wait);
