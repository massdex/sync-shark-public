using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record FolderChanges([property: JsonRequired] string Account, [property: JsonRequired] string Cursor);
