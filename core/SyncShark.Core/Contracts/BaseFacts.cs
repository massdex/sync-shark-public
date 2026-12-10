namespace SyncShark.Core.Contracts;

public sealed record BaseFacts(bool IsFolder, long? LocalFileId, long? LocalSize, long? LocalMtimeTicks, string? RemoteId, string? RemoteRev, string? RemoteHash, long? RemoteSize, long? RemoteModified);
