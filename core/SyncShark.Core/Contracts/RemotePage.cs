namespace SyncShark.Core.Contracts;

public sealed record RemotePage(IReadOnlyList<RemoteSeen> Entries, string Cursor, bool HasMore);
