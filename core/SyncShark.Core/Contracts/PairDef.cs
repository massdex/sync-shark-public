namespace SyncShark.Core.Contracts;

public sealed record PairRules(IReadOnlyList<Exclusion> Exclusions, IReadOnlyList<IgnoreRule> Ignores);

public sealed record RootIds(long VolumeSerial, string LocalRootFileId, string RemoteRootId, string RemoteNamespaceId);

public sealed record PairDef(string Id, string Name, bool Enabled, string LocalRoot, string RemoteRoot, string Provider, string ConnectionId, PairRules Rules, FirstRunPolicy FirstSyncPolicy, bool FirstSyncDone, RootIds? Roots, string? LastError);
