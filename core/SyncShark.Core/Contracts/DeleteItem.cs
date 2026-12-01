namespace SyncShark.Core.Contracts;

public sealed record DeleteItem(string RemotePath, string? ParentRev);
