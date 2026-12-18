using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record ItemThumbnails([property: JsonRequired] string Account, [property: JsonRequired] string[] Paths, [property: JsonRequired] string Size);
