namespace SyncShark.Core.Contracts;

/// <summary>A folder state: Both = Not synced, Local = Only on this PC, Remote = Only in Dropbox; no record at or above = Synced.</summary>
public enum Kept { Both = 0, Local, Remote }

/// <summary>One folder state per path key; Since is when it entered Not synced (set only for Both).</summary>
public sealed record Exclusion(string Path, Kept Kept = Kept.Both,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null);
