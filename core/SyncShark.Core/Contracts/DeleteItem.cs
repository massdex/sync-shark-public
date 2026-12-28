namespace SyncShark.Core.Contracts;

/// <summary>Identifies the remote deletion target and any required revision or item identity.
/// The writer asks Confirm after its last wait, just before it sends; a no or a failure sends nothing. The writer may report that failure as its own, so the asker awaits its question again. All deletes in one call carry the same question, or none.</summary>
public sealed record DeleteItem(string RemotePath, string? ParentRev, string? Id=null, Func<CancellationToken,Task<bool>>? Confirm=null);
