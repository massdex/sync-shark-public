namespace SyncShark.Core.Contracts;

/// <summary>A confirmed removal of Side's copy of Path; RootId and, for a file root, Version pin what the Save confirmed.</summary>
public sealed record PendingRemoval(string Path, Side Side, string RootId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Version = null)
{
    /// <summary>The saved version of a file root: PC size and time, or the Dropbox revision; null for a folder.</summary>
    public static string? VersionOf(ItemRow row, Side side) => side == Side.Local
        ? row.Local is { IsFolder: false } l ? FormattableString.Invariant($"{l.Size}:{l.MtimeTicks}") : null
        : row.Remote is { IsFolder: false } r ? r.Rev : null;
}
