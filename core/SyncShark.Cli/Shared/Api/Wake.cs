using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>The answer to a watch: the new state generation and how far the watched log reaches.</summary>
public sealed record Wake(long Generation, long? Position, bool Available) {
    /// <summary>Whether the watched log reached its end and delivered its final lines.</summary>
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Closed { get; init; }
    /// <summary>The reason the watch ended early, when it did.</summary>
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? Fault { get; init; }
    /// <summary>The last generation that invalidated full status.</summary>
    public long LastStatusChange { get; init; }
    /// <summary>Complete current state of running pairs by ID. When omitted the client uses paged status.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,PairLiveStatus>? LivePairs { get; init; }
}
