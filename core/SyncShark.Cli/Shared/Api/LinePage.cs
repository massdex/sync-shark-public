using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One page of a run's log lines with the cursors needed to continue in either direction.</summary>
public sealed record LinePage(IReadOnlyList<LogLineInfo> Items, long Position, long? Next,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? PreviousUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? End = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OlderPage? Older = null);
