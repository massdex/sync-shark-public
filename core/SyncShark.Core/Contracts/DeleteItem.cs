namespace SyncShark.Core.Contracts;

/// <summary>Identifies the remote deletion target and any required revision or item identity.</summary>
public sealed record DeleteItem(string RemotePath, string? ParentRev, string? Id=null);
