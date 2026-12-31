using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Carries the change cursor and retry delay, or the resolved parent of an ID listing and the name its service gives it.</summary>
public sealed record FolderCursor([property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Cursor, [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] double? Backoff = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ParentId = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ParentName = null);
