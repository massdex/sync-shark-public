namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for ItemPath.</summary>
public sealed record ItemPath([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string Path);
