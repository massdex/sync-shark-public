namespace SyncShark.Core.Store;

/// <summary>The appearance that Desktop and Android show before the host starts, read-only; never opens or recovers the database.</summary>
public static class LaunchAppearance
{
    /// <summary>Reads the host file without exposing pair definitions or any store operations.</summary>
    public static (ThemeMode Theme, StatusIconStyle Icons) Read(string localAppData)
    {
        var saved = SettingsFile.Read(SettingsFile.PathFor(ResourceNames.DatabasePath(localAppData)));
        return (saved?.Theme ?? ThemeMode.System, saved?.StatusIcons ?? StatusIconStyle.Combined);
    }
}
