namespace SyncShark.Core.Act;

/// <summary>File-system reads shared by the Windows and Android local adapters.</summary>
public static class LocalFileReads
{
    /// <inheritdoc cref="ILocalFiles.RootExists"/>
    public static bool RootExists(string path) => Directory.Exists(path);
}
