namespace SyncShark.Dropbox;

/// <summary>Maps namespace paths without discarding the spelling reported by Dropbox.</summary>
public sealed class DropboxPaths
{
    public static string Remote(string root, string relative) => PathNames.RootedDropboxPath(root, relative.Length == 0 ? relative : ContainedRelative(relative));
    public static string ContainedRelative(string relative)
    {
        if (relative.Contains('\\') || relative.Any(char.IsControl) || relative.Split('/').Any(p => p is "" or "." or "..")) throw new InvalidDataException();
        return relative;
    }
    public static string Relative(string root, string path)
    {
        root = PathNames.TrimDropboxRoot(root);
        return PathNames.Same(path, root) ? "" : ContainedRelative(PathNames.RelativeUnderDropboxRoot(root, path) ?? throw new InvalidDataException());
    }
}
