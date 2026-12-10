using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemMetadata(string Path,string Id,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Rev,bool IsFolder,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Size,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Modified,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Hash);
