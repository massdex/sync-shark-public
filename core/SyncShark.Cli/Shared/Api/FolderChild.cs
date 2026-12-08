using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

public sealed record FolderChild(string Name, bool IsFolder,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Size = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Modified = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Folder = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? Deleted = null);
