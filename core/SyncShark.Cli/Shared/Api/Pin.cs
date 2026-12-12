namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for Pin.</summary>
public sealed record Pin([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string Path, [property: System.Text.Json.Serialization.JsonRequired] bool Pinned);
