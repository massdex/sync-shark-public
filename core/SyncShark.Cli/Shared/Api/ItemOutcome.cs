using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Reports the status, returned value or failure for one selected path.</summary>
public sealed record ItemOutcome([property: JsonRequired] string Path, [property: JsonRequired] string Status, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Reason=null, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] object? Value=null, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Destination=null);
