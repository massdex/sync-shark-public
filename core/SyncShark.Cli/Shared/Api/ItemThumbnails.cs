using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests small pictures of the named account files in one size.</summary>
public sealed record ItemThumbnails([property: JsonRequired] string Account, [property: JsonRequired] string[] Paths, [property: JsonRequired] ThumbnailSize Size);
