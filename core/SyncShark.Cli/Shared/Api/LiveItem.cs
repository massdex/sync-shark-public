using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record LiveItem([property: JsonRequired] string Path, [property: JsonRequired] string Id, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Rev=null);
