namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for DeleteRefusedVersion.</summary>
public sealed record DeleteRefusedVersion([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string Path, [property: System.Text.Json.Serialization.JsonRequired] string Version);
