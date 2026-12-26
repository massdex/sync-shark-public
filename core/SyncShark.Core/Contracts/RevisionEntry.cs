namespace SyncShark.Core.Contracts;
/// <summary>Describes the revision, modified time and size of a historical file version.</summary>
public sealed record RevisionEntry(string Rev,long Modified,long Size);
