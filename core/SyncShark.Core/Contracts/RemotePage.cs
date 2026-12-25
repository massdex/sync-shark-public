namespace SyncShark.Core.Contracts;

/// <summary>One page of a Dropbox listing, with the cursor that continues it.</summary>
public sealed record RemotePage(IReadOnlyList<RemoteSeen> Entries, string Cursor, bool HasMore);
