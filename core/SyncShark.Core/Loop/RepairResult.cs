namespace SyncShark.Core.Loop;

/// <summary>What one repair read and stored. Unread: only the range's own folder could not be scanned on the PC, and it is stored as unread.</summary>
public sealed record RepairResult(bool LocalComplete, bool RemoteComplete, int Dirtied, JournalPosition LocalStart, string RemoteStart, bool Unread = false);
