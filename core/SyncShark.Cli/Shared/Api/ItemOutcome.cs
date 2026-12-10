using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemOutcome([property: JsonRequired] string Path, [property: JsonRequired] string Status, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Reason=null, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] object? Value=null, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Destination=null);
