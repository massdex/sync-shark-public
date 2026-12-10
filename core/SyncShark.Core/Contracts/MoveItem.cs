namespace SyncShark.Core.Contracts;

public sealed record MoveItem(string FromPath, string ToPath, string? Id=null, string? DestinationNamespace=null);
