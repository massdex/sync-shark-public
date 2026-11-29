namespace SyncShark.Core.Contracts;

public sealed record LocalFacts(bool IsFolder, long FileId, long Size, long MtimeTicks);

public sealed record RemoteFacts(bool IsFolder, string Id, string? Rev, string? Hash, long Size, long Modified);

public sealed record BaseFacts(bool IsFolder, long? LocalFileId, long? LocalSize, long? LocalMtimeTicks, string? RemoteId, string? RemoteRev, string? RemoteHash, long? RemoteSize, long? RemoteModified);

public sealed record ItemRow(string Key, string Path, string? LocalName, string? RemoteName, LocalFacts? Local, RemoteFacts? Remote, BaseFacts? Base, int Tries, string? LastError);

public sealed record LocalSeen(string Path, LocalFacts? Facts);

public sealed record RemoteSeen(string Path, RemoteFacts? Facts);
