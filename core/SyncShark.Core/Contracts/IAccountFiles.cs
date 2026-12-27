namespace SyncShark.Core.Contracts;

/// <summary>Account actions which do not require an enrolled pair.</summary>
public interface IAccountFiles
{
    /// <summary>A reader and writer for the user's own home space, which on some team accounts is not the space that pairs sync with.</summary>
    (IRemoteReader Reader,IRemoteWriter Writer) ForHome();
    /// <summary>Maximum number of items in a delete request.</summary>
    int DeleteMaximum {get;}
    /// <summary>Maximum batch size for the requested copy or move operation.</summary>
    int RelocateMaximum(bool copy);
    /// <summary>Returns the namespace identifier when the destination needs namespace addressing.</summary>
    string? DestinationNamespace(string path,string id);
    /// <summary>Moves or copies the selected items and returns their individual outcomes. Each request asks confirm after its last wait, just before it is sent; a no sends none of its items.</summary>
    Task<IReadOnlyList<WriteResult>> Relocate(IReadOnlyList<MoveItem> moves,bool copy,CancellationToken ct,Func<CancellationToken,Task<bool>>? confirm=null);
    /// <summary>Obtains a share link or the reason the request failed.</summary>
    Task<(string? Link,WriteResult? Failure)> Link(string path,CancellationToken ct);
    /// <summary>Lists the available revisions and deletion state for a path.</summary>
    Task<RevisionList> Revisions(string path,CancellationToken ct);
    /// <summary>Restores the requested version of a file.</summary>
    Task<WriteResult> Restore(string path,string? rev,CancellationToken ct);
    /// <summary>Opens the preview content or folder archive and its size when known.</summary>
    Task<(Stream Body,long? Size)> Content(string path,bool zip,CancellationToken ct);
    /// <summary>Obtains a temporary playback URL for a video.</summary>
    Task<string> VideoLink(string path,CancellationToken ct);
}
