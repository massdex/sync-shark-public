namespace SyncShark.Cli.Shared.Api;

/// <summary>One log record's timestamp and event with its physical byte range and final-record marker.</summary>
public sealed record LogLineInfo(DateTimeOffset At, RunEvent Event,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? RecordEnd = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Open = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? RecordStart = null);
