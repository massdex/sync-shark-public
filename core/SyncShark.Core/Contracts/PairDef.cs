using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

/// <summary>One sync pair: its name, both roots, the account, its rules, the identities its roots were bound to, and the error that holds the whole pair.</summary>
public sealed record PairDef(string Id, string Name, string LocalRoot, string RemoteRoot, string Provider, string ConnectionId, PairRules Rules, RootIds? Roots, string? LastError)
{
    /// <summary>The <see cref="Provider"/> of a Google Drive pair, as its row holds it.</summary>
    public const string GoogleDrive = "google-drive";

    /// <summary>The local volume classification recorded with this binding, not part of the client definition.</summary>
    [JsonIgnore]
    public DriveType? LocalDriveType { get; init; }

    /// <summary>The chosen folder identity, independent of the current label and runtime binding.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RemoteRootId { get; init; }

    /// <summary>Whether both definitions map the same local folder to the same account and folder.</summary>
    public bool SameEndpoints(PairDef other) => ConnectionId == other.ConnectionId && PathNames.SameSpelling(LocalRoot, other.LocalRoot) &&
        (RemoteRootId == null && other.RemoteRootId == null ? PathNames.Same(RemoteRoot, other.RemoteRoot) : RemoteRootId == other.RemoteRootId);

    /// <summary>Whether both pairs use the same namespace of the same account on the same service.</summary>
    public bool SameAccountSpace(PairDef other) => (Provider, ConnectionId, Roots?.RemoteNamespaceId) == (other.Provider, other.ConnectionId, other.Roots?.RemoteNamespaceId);

    /// <summary>Compares independently decoded definitions, including each ordered rule list.</summary>
    public static bool SameValues(PairDef? a,PairDef? b) {
        if(a==b) return true;
        if(a==null || b==null) return false;
        var x=a.Rules; var y=b.Rules;
        return x.Exclusions.SequenceEqual(y.Exclusions) && x.Ignores.SequenceEqual(y.Ignores) &&
            (x.GlobalIgnores ?? []).SequenceEqual(y.GlobalIgnores ?? []) && x.FirstSyncs.SequenceEqual(y.FirstSyncs) && x.Removals.SequenceEqual(y.Removals) &&
            a with { LocalDriveType=b.LocalDriveType, Rules=x with { Exclusions=y.Exclusions, Ignores=y.Ignores, GlobalIgnores=y.GlobalIgnores, FirstSyncs=y.FirstSyncs, Removals=y.Removals } } == b;
    }

    /// <summary>No whole-pair first sync is pending.</summary>
    public bool FirstSyncDone => !Rules.FirstSyncs.Any(r => r.Path.Length == 0);
}
