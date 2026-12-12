namespace SyncShark.Core.Contracts;

/// <summary>A folder state: Both = Not synced, Local = Only on this PC, Remote = Only in Dropbox; no record at or above = Synced.</summary>
public enum Kept { Both = 0, Local, Remote }
