using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record FolderCursor([property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Cursor, [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] double? Backoff = null);
