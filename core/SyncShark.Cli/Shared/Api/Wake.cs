using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record Wake(long Generation, long? Position, bool Available) {
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Closed { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Fault { get; init; }
    /// <summary>The last generation that invalidated full status; absent from older hosts.</summary>
    public long? LastStatusChange { get; init; }
    /// <summary>Complete current state of running pairs by ID. When omitted the client uses paged status.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,PairLiveStatus>? LivePairs { get; init; }
}
