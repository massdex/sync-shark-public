using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record VersionItem([property: JsonRequired] string Path, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Rev=null);
