namespace SyncShark.Core.Contracts;

/// <summary>How a first sync treats an item that exists on one side and has no record; CopyOnly copies from the source side named by Differs.</summary>
public enum OneSidePolicy { KeepEverything, RespectDeletes, MatchExactly, CopyOnly }
