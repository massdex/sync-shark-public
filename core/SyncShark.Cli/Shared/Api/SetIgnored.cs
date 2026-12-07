namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for SetIgnored.</summary>
public sealed record SetIgnored([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string Path, [property: System.Text.Json.Serialization.JsonRequired] bool Ignored);
