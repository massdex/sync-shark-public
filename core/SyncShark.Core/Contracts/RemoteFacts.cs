namespace SyncShark.Core.Contracts;

public sealed record RemoteFacts(bool IsFolder, string Id, string? Rev, string? Hash, long Size, long Modified)
{
    // Negative sizes preserve presence; -1 means unreadable, not export-only.
    public const long NonDownloadable = -2;
}
