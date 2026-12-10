using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemStat([property: JsonRequired] string Account,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Path=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Id=null);
