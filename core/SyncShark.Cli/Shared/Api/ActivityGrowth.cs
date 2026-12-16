using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One observed log boundary, or a newly selected current log to capture.</summary>
public sealed record ActivityGrowth(
    [property: JsonRequired] string Pair,
    [property: JsonRequired] string Log,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? End = null);
