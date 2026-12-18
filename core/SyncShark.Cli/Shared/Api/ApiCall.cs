namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for ApiCall.</summary>
public sealed record ApiCall([property: System.Text.Json.Serialization.JsonRequired] int Version, [property: System.Text.Json.Serialization.JsonRequired] string Method, [property: System.Text.Json.Serialization.JsonRequired] System.Text.Json.JsonElement Params, string? Instance = null);
