namespace SyncShark.Core.Contracts;

/// <summary>One Dropbox item as last listed: kind, id, revision, content hash, size and modified time. A negative size marks an item that exists but has no readable content.</summary>
public sealed record RemoteFacts(bool IsFolder, string Id, string? Rev, string? Hash, long Size, long Modified)
{
    /// <summary>The size of a file Dropbox can only export, not download; -1 means unreadable.</summary>
    public const long NonDownloadable = -2;
    /// <summary>Put before a revision, it addresses that version of a file in place of a path.</summary>
    public const string RevisionPrefix = "rev:";
}
