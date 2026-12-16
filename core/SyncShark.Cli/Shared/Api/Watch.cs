using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record Watch([property: JsonRequired] long Generation, string? Pair = null, string? Log = null, long? Position = null) {
    /// <summary>True follows activity with its snapshot; false follows only the log cursor. Omitted for legacy combined watches.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FollowActivity { get; init; }
}
