using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One child of a browsed folder; NotSynced marks a Not synced folder whose root exists on both sides (broken-sync icon). Appeared means the Save planner has observed a copy on the emptied side. Preview and Thumbnail say what Dropbox can make of an account's file.</summary>
public sealed record FolderChild(string Name, bool IsFolder,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Size = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Modified = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Folder = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? Deleted = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? NotSynced = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Appeared = false,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Id = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Rev = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Preview = false,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Thumbnail = false);
