namespace SyncShark.Core.Contracts;

public sealed record PairDef(string Id, string Name, bool Enabled, string LocalRoot, string RemoteRoot, string Provider, string ConnectionId, PairRules Rules, FirstRunPolicy FirstSyncPolicy, bool FirstSyncDone, RootIds? Roots, string? LastError);
