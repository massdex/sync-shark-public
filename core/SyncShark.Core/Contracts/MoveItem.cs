namespace SyncShark.Core.Contracts;

/// <summary>Describes a remote relocation and optional source identity and destination namespace.</summary>
public sealed record MoveItem(string FromPath, string ToPath, string? Id=null, string? DestinationNamespace=null);
