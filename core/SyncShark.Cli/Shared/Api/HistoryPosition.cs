using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One source’s readable fence, live cursor and next older candidate.</summary>
public sealed record HistoryPosition(
    [property: JsonRequired] string Pair,
    [property: JsonRequired] string Log,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? End,
    [property: JsonRequired] long Before,
    [property: JsonRequired] long Forward,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string,DateTimeOffset>? Ended = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string,DateTimeOffset>? LiveEnded = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HistoryKey? Head = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? HeadAt = null,
    [property: JsonRequired] bool Current = false,
    [property: JsonRequired] bool Closed = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Fault = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RunLines? FailedRead = null);
