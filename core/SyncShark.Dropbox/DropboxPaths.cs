namespace SyncShark.Dropbox;

/// <summary>Refuses an answer about another place than the one that was asked.</summary>
internal static class DropboxPaths
{
    // Parsing a path makes each part of it storable, so only its place is asked here.
    internal static void RequireUnder(string root, string path)
    {
        if (PathNames.RelativeUnderDropboxRoot(root, path) == null && !PathNames.Same(path, root))
            throw new InvalidDataException();
    }
}
