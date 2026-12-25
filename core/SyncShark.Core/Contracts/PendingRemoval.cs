using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

/// <summary>A removal of Side's copy of Path. RootId and, for a file root, Version pin the copy that goes; without RootId it has not started
/// and waits until Path has synced.</summary>
public sealed record PendingRemoval(string Path, Side Side,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RootId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version = null)
{
    /// <summary>Whether the copy may already be going.</summary>
    [JsonIgnore] public bool Started => RootId != null;
    /// <summary>The side that keeps Path.</summary>
    [JsonIgnore] public Kept Kept => Side == Side.Local ? Kept.Remote : Kept.Local;

    /// <summary>The removal of side's copy as root records it, or null when that side has none.</summary>
    public static PendingRemoval? Of(string path, Side side, ItemRow? root) =>
        (side == Side.Local ? root?.Local?.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture) : root?.Remote?.Id) is { } id
            ? new(path, side, id, VersionOf(root!, side)) : null;

    /// <summary>The saved version of a file root: PC size and time, or the Dropbox revision; null for a folder.</summary>
    public static string? VersionOf(ItemRow row, Side side) => side == Side.Local
        ? row.Local is { IsFolder: false } l ? FormattableString.Invariant($"{l.Size}:{l.MtimeTicks}") : null
        : row.Remote is { IsFolder: false } r ? r.Rev : null;
}
