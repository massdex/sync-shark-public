namespace SyncShark.Core.Contracts;
/// <summary>Reports available file versions and whether the provider has more history.</summary>
public sealed record RevisionList(bool IsDeleted,RevisionEntry[] Items,bool More);
