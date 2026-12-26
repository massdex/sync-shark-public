using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One log record's timestamp and event with its physical byte range and final-record marker.</summary>
public sealed record LogLineInfo(DateTimeOffset At, RunEvent Event,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? RecordEnd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Open = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? RecordStart = null);
