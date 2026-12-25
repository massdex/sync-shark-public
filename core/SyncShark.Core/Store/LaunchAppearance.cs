namespace SyncShark.Core.Store;

/// <summary>Read-only Desktop appearance before host attachment; never opens or recovers the database.</summary>
public static class LaunchAppearance
{
    /// <summary>Reads the host file without exposing pair definitions or any store operations.</summary>
    public static (ThemeMode Theme, StatusIconStyle Icons) Read(string localAppData)
    {
        var saved = SettingsFile.Read(SettingsFile.PathFor(ResourceNames.DatabasePath(localAppData)));
        return (saved?.Theme ?? ThemeMode.System, saved?.StatusIcons ?? StatusIconStyle.Combined);
    }
}
