namespace SyncShark.Core.LocalFeed;

/// <summary>Enumerate one level lazily. Missing, inaccessible and empty are distinct at the caller.</summary>
public static class LocalChildren
{
    public static IEnumerable<FileSystemInfo> In(string directory) => new DirectoryInfo(directory).EnumerateFileSystemInfos();
}
