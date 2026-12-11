namespace SyncShark.Core.Contracts;

public sealed record PairDef(string Id, string Name, string LocalRoot, string RemoteRoot, string Provider, string ConnectionId, PairRules Rules, RootIds? Roots, string? LastError)
{
    /// <summary>Whether both definitions map the same local folder to the same account and folder.</summary>
    public bool SameEndpoints(PairDef other) => ConnectionId == other.ConnectionId && PathNames.Same(LocalRoot, other.LocalRoot) && PathNames.Same(RemoteRoot, other.RemoteRoot);

    /// <summary>No whole-pair first sync is pending.</summary>
    public bool FirstSyncDone => !Rules.FirstSyncs.Any(r => r.Path.Length == 0);
}
