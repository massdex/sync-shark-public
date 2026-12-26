namespace SyncShark.Core.LocalFeed;

/// <summary>Selects an installed executable icon for the Explorer navigation pane.</summary>
internal static class ExplorerIcon
{
    private static IEnumerable<string> DropboxExecutables()
    {
        const string appPath = @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Dropbox.exe";
        foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
            if (Microsoft.Win32.Registry.GetValue(hive + appPath, "", null) is string path) yield return path.Trim('"');
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
            if (Environment.GetFolderPath(folder) is { Length: > 0 } root) yield return Path.Combine(root, "Dropbox", "Client", "Dropbox.exe");
    }
    // A check passes candidates to stand in for an installed Dropbox; the product looks for it.
    internal static string Resource(bool dropbox, IEnumerable<string>? candidates = null)
    {
        var executable = dropbox ? (candidates ?? DropboxExecutables()).FirstOrDefault(path => Path.IsPathFullyQualified(path) && File.Exists(path)) : null;
        return (executable ?? Environment.ProcessPath ?? throw new InvalidOperationException(nameof(Environment.ProcessPath))) + ",0";
    }
}
