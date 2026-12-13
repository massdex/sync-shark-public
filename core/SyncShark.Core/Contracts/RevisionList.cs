namespace SyncShark.Core.Contracts;
/// <summary>Reports whether the path is deleted, its returned file versions and whether more history exists.</summary>
public sealed record RevisionList(bool IsDeleted,RevisionEntry[] Items,bool More);
