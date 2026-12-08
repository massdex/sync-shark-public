namespace SyncShark.Core.Contracts;

public sealed record PairDef(string Id, string Name, bool Enabled, string LocalRoot, string RemoteRoot, string Provider, string ConnectionId, PairRules Rules, RootIds? Roots, string? LastError)
{
    /// <summary>No whole-pair first sync is pending.</summary>
    public bool FirstSyncDone => !Rules.FirstSyncs.Any(r => r.Path.Length == 0);
}
