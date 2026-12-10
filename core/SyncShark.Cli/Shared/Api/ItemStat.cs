using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemStat([property: JsonRequired] string Account,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Path=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Id=null);
public sealed record ItemMetadata(string Path,string Id,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Rev,bool IsFolder,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Size,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Modified,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Hash);
