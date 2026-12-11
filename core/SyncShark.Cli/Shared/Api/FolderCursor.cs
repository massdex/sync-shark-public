using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Carries the folder change cursor and optional retry delay.</summary>
public sealed record FolderCursor([property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Cursor, [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] double? Backoff = null);
