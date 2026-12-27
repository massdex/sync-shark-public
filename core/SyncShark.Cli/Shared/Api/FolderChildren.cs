using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>An empty path requests the pair root. A supplied ParentId selects ID-based browsing.</summary>
public sealed record FolderChildren([property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Pair, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Side, [property: JsonRequired] string Path,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Paged = false, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Account = null, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? IncludeDeleted = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool SingleSide = false,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool StrictMissing = false,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ParentId = null);
