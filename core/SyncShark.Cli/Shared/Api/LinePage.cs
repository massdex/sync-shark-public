namespace SyncShark.Cli.Shared.Api;

/// <summary>One page of a run's log lines with the cursors needed to continue in either direction.</summary>
public sealed record LinePage(IReadOnlyList<LogLineInfo> Items, long Position, long? Next,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? PreviousUtc = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? End = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] OlderPage? Older = null);
