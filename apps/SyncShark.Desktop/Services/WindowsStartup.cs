namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The Windows registration that starts the Desktop in the tray at sign-in.</summary>
internal static class WindowsStartup
{
    // The host owns the unsuffixed Run value. Only inspect or change the Desktop value.
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly string StartupName = Path.GetFileNameWithoutExtension(global::SyncShark.Cli.Shared.InstallerNames.DesktopExecutable);
    private static string DesktopCommand => "\"" + Path.Combine(AppContext.BaseDirectory, global::SyncShark.Cli.Shared.InstallerNames.DesktopExecutable) + "\"";
    // The tray switch comes from the launch contract (ExplorerMenu/contract.json) that setup's registration also reads.
    private static string StartupCommand => DesktopCommand + " " + DesktopLaunch.TrayArgument;

    private static bool IsDesktopStartup(object? value) => value is string command &&
        (string.Equals(command, StartupCommand, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, DesktopCommand, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether Windows starts the Desktop at sign-in.</summary>
    internal static bool IsOn(string runKey)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey);
        return IsDesktopStartup(key?.GetValue(StartupName));
    }

    /// <summary>Turns the start at sign-in on or off; an entry of another program under this name is refused.</summary>
    internal static void Set(bool enabled, string runKey)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKey);
        if (key.GetValue(StartupName) is { } existing && !IsDesktopStartup(existing))
            throw new InvalidOperationException(ClientText.Get(ClientKey.StartupEntryInUse));
        if (enabled) key.SetValue(StartupName, StartupCommand);
        else key.DeleteValue(StartupName, false);
    }
}
