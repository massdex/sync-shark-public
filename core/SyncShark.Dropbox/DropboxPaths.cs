namespace SyncShark.Dropbox;

/// <summary>Maps namespace paths without discarding the spelling reported by Dropbox.</summary>
public sealed class DropboxPaths
{
    public static string Remote(string root, string relative) => PathNames.RootedDropboxPath(root, relative.Length == 0 ? relative : ContainedRelative(relative));
    public static string ContainedRelative(string relative)
    {
        try { return PathNames.NormalizeInventoryPath(relative); }
        catch (ArgumentException) { throw new InvalidDataException(); }
    }
    public static string Relative(string root, string path)
    {
        root = PathNames.TrimDropboxRoot(root);
        return PathNames.Same(path, root) ? "" : ContainedRelative(PathNames.RelativeUnderDropboxRoot(root, path) ?? throw new InvalidDataException());
    }
}
