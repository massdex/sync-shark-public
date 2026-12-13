namespace SyncShark.Core.Contracts;

public sealed record RootIds(long VolumeSerial, string LocalRootFileId, string RemoteRootId, string RemoteNamespaceId);
