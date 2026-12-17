namespace SyncShark.Core.LocalFeed;

/// <summary>Enumerate one level lazily. Missing, inaccessible and empty are distinct at the caller.</summary>
public static class LocalChildren
{
    /// <summary>Enumerates direct filesystem children without suppressing listing errors.</summary>
    public static IEnumerable<FileSystemInfo> In(string directory) => new DirectoryInfo(directory).EnumerateFileSystemInfos();
}
