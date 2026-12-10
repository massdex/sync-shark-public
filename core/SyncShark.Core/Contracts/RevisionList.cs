namespace SyncShark.Core.Contracts;
public sealed record RevisionList(bool IsDeleted,RevisionEntry[] Items,bool More);
