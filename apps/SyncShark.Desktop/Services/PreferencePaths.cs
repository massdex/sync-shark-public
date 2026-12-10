namespace Massdex.SyncShark.Desktop.Services;

/// <summary>
/// Owns the one folder the Desktop saves its preferences in and each preference's file name, so every saved
/// file stays in the same place earlier builds wrote it.
/// </summary>
internal sealed class PreferencePaths
{
    private PreferencePaths(string themeFile)
    {
        Theme = themeFile;
        var folder = Path.GetDirectoryName(themeFile) ?? "";
        FixWindowsNames = Path.Combine(folder, "fix-windows-names.txt");
        IconStyle = Path.Combine(folder, "status-icons.txt");
    }

    /// <summary>The per-user local app-data folder under the Desktop product name.</summary>
    internal static PreferencePaths Default { get; } =
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), InstanceName.Product, "theme.txt"));

    /// <summary>The theme file the caller supplied, with the other two preferences kept beside it.</summary>
    internal static PreferencePaths Beside(string themeFile) => new(themeFile);

    /// <summary>The saved theme choice.</summary>
    internal string Theme { get; }

    /// <summary>The saved automatic-rename setting.</summary>
    internal string FixWindowsNames { get; }

    /// <summary>The saved activity-mark style.</summary>
    internal string IconStyle { get; }
}
