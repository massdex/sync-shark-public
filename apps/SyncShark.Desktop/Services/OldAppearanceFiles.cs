using Massdex.SyncShark.Desktop.ViewModels.Settings;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The theme and status icons that older versions kept in two files, taken over for a setting the host does not have yet.</summary>
internal sealed class OldAppearanceFiles(string themeFile)
{
    private string? unread = themeFile;

    /// <summary>Consults the files only on the first attached status, and only for missing settings.</summary>
    internal void Import(AppSettings settings, SettingPreference<ThemeMode> theme, SettingPreference<StatusIconStyle> icons)
    {
        if (unread is not { } path) return;
        unread = null;
        if (settings.Theme == null) Import(path, theme, ClientKey.ThemeChoice);
        if (settings.StatusIcons == null) Import(Path.Combine(Path.GetDirectoryName(path) ?? "", "status-icons.txt"), icons, ClientKey.StatusIconStyle);
    }

    private static void Import<T>(string path, SettingPreference<T> row, ClientKey key) where T : struct, Enum
    {
        try {
            if (EnumNames.TryExact<T>(File.ReadAllText(path).Trim(), out var saved)) row.Import(saved);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            row.ErrorMessage = ClientText.PreferenceUnreadable(ClientText.Get(key), row.Report(error));
        }
    }
}
