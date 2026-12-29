using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>A request for a run's log lines, bounded by record position, time window or an older-page cursor. Account and Device, given together, name another device of the account; without them, this one is read.</summary>
public sealed record RunLines([property: JsonRequired] string Pair, [property: JsonRequired] string Log, long After = 0, bool ShowFiles = false, long? End = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Until = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RunWindow = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HistoryPath? Scope = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OlderPage? Older = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Account = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Device = null);
