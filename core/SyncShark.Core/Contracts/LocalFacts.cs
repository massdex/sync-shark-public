namespace SyncShark.Core.Contracts;

public sealed record LocalFacts(bool IsFolder, long FileId, long Size, long MtimeTicks)
{
    internal static LocalFacts Unread(bool isFolder) => new(isFolder, 0, -1, 0);
}
