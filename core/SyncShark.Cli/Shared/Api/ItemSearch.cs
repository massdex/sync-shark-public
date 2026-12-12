using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record ItemSearch([property: JsonRequired] string Account, [property: JsonRequired] string Path, [property: JsonRequired] string Query) : ICursorListingRequest;
