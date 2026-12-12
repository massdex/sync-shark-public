using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Identifies the item and optional revision observed when the user selected a path.</summary>
public sealed record LiveItem([property: JsonRequired] string Path, [property: JsonRequired] string Id, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Rev=null);
