using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Looks up account metadata by path or item identity.</summary>
public sealed record ItemStat([property: JsonRequired] string Account,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Path=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Id=null);
