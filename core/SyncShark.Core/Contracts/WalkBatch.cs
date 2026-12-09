namespace SyncShark.Core.Contracts;

/// <summary>One page of a local walk: the items read and the items that could not be read.</summary>
public sealed record WalkBatch(IReadOnlyList<LocalSeen> Seen, IReadOnlyList<(string Key, bool IsFolder)> Unread);
