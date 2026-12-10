namespace SyncShark.Core.Contracts;

/// <summary>Account actions which do not require an enrolled pair.</summary>
public interface IAccountFiles
{
    int DeleteMaximum {get;}
    int RelocateMaximum(bool copy);
    string? DestinationNamespace(string path,string id);
    Task<IReadOnlyList<WriteResult>> Relocate(IReadOnlyList<MoveItem> moves,bool copy,CancellationToken ct);
    Task<(string? Link,WriteResult? Failure)> Link(string path,CancellationToken ct);
    Task<RevisionList> Revisions(string path,CancellationToken ct);
    Task<WriteResult> Restore(string path,string? rev,CancellationToken ct);
    Task<(Stream Body,long? Size)> Content(string path,bool zip,CancellationToken ct);
    Task<string> VideoLink(string path,CancellationToken ct);
}
