using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Lists the kept logs of one pair, newest first, a page at a time. Account and Device, given together, name another device of the account; without them, this one is read.</summary>
public sealed record RunList([property: JsonRequired] string Pair, string? After = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Account = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Device = null);
