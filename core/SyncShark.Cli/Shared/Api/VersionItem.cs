using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Names a selected path and the revision requested for it.</summary>
public sealed record VersionItem([property: JsonRequired] string Path, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Rev=null);
