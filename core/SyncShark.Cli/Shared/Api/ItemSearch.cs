using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Searches one account folder and streams the matching rows.</summary>
public sealed record ItemSearch([property: JsonRequired] string Account, [property: JsonRequired] string Path, [property: JsonRequired] string Query) : ICursorListingRequest;
