using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Waits until the host state passes a generation or the named log grows past a position.</summary>
public sealed record Watch([property: JsonRequired] long Generation, string? Pair = null, string? Log = null, long? Position = null) {
    /// <summary>True follows activity with its snapshot; false follows only the log cursor. Omitted to wait for either, without the snapshot.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FollowActivity { get; init; }
}
