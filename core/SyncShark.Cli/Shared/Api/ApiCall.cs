using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One call frame: the protocol version, the method, its input and the host instance it is meant for.</summary>
public sealed record ApiCall([property: JsonRequired] int Version, [property: JsonRequired] string Method, [property: JsonRequired] System.Text.Json.JsonElement Params, string? Instance = null);
