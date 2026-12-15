namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for ItemPath; with Notice, the stored path acts only while its row still holds that visible notice reason.</summary>
public sealed record ItemPath([property: System.Text.Json.Serialization.JsonRequired] string Pair, [property: System.Text.Json.Serialization.JsonRequired] string Path, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Notice = null);
