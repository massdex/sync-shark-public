using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Lists the kept logs of one pair, newest first, a page at a time.</summary>
public sealed record RunList([property: JsonRequired] string Pair, string? After = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null);
