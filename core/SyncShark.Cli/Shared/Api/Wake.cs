using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record Wake(long Generation, long? Position, bool Available) {
    /// <summary>Whether the watched log reached its end and delivered its final lines.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Closed { get; init; }
    /// <summary>The reason the watch ended early, when it did.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Fault { get; init; }
    /// <summary>The last generation that invalidated full status; absent from older hosts.</summary>
    public long? LastStatusChange { get; init; }
    /// <summary>Complete current state of running pairs by ID. When omitted the client uses paged status.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,PairLiveStatus>? LivePairs { get; init; }
}
