namespace SyncShark.Core.Contracts;
public sealed record RevisionList(bool IsDeleted,RevisionEntry[] Items,bool More);
public sealed record RevisionEntry(string Rev,long Modified,long Size);
