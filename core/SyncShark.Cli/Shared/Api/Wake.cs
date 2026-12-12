using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record Wake(long Generation, long? Position, bool Available) {
    /// <summary>The last generation that invalidated full status; absent from older hosts.</summary>
    public long? LastStatusChange { get; init; }
    /// <summary>Complete current state of running pairs by ID. When omitted the client uses paged status.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,PairLiveStatus>? LivePairs { get; init; }
}
