using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for ItemPath; with Notice, the stored path acts only while its row still holds that visible notice reason.</summary>
public sealed record ItemPath([property: JsonRequired] string Pair, [property: JsonRequired] string Path, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Notice = null);
