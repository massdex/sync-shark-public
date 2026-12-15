namespace SyncShark.Core.Contracts;
/// <summary>Reports whether the path is deleted, its returned file versions and whether more history exists.</summary>
public sealed record RevisionList(bool IsDeleted,IReadOnlyList<RevisionEntry> Items,bool More)
{
    /// <summary>Snapshot the supplied versions so neither endpoint can mutate the reply.</summary>
    public IReadOnlyList<RevisionEntry> Items { get; } = Items is null ? null! : Array.AsReadOnly(Items.ToArray());
}
