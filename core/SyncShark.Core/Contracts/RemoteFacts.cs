namespace SyncShark.Core.Contracts;

public sealed record RemoteFacts(bool IsFolder, string Id, string? Rev, string? Hash, long Size, long Modified);
