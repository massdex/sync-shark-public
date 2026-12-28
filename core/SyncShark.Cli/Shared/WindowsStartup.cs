using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared;

/// <summary>One Windows registration that starts a program of this installation at sign-in. The value is named after the program; the first command is the one written, the others are older forms of it.</summary>
internal sealed class WindowsStartup(string executable, params string[] commands)
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    /// <summary>The Desktop in the tray.</summary>
    internal static readonly WindowsStartup Tray = new(InstallerNames.DesktopExecutable,
        Program(InstallerNames.DesktopExecutable) + " " + TrayArgument(), Program(InstallerNames.DesktopExecutable));
    /// <summary>The host that syncs, started directly: the command-line program would open a console window at sign-in.</summary>
    internal static readonly WindowsStartup Sync = new(InstallerNames.HostExecutable, Program(InstallerNames.HostExecutable),
        Program(InstallerNames.HostExecutable) + " " + ResourceNames.HostReadyArgument,
        Program(InstallerNames.CliExecutable) + " " + CliSyntax.Verb(CommandKeys.HostStart));
    private readonly string name = Path.GetFileNameWithoutExtension(executable);

    // The tray switch comes from the launch contract that setup's registration also reads.
    private static string TrayArgument()
    {
        using var contract = EmbeddedJson.Load(typeof(WindowsStartup).Assembly, "ExplorerMenu.contract.json");
        return contract.RootElement.GetProperty("TrayArgument").GetString()!;
    }

    private static string Program(string executable) => "\"" + Path.Combine(AppContext.BaseDirectory, executable) + "\"";

    private bool IsOwn(object? value) => value is string command && commands.Contains(command, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether Windows starts the program at sign-in.</summary>
    internal bool IsOn(string runKey)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey);
        return IsOwn(key?.GetValue(name));
    }

    /// <summary>Turns the start at sign-in on or off; an entry of another program under this name is refused.</summary>
    internal void Set(bool enabled, string runKey)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKey);
        var existing = key.GetValue(name);
        if (existing != null && !IsOwn(existing))
            throw new InvalidOperationException(Text.Get(TextKey.StartupEntryInUse));
        if (!enabled) key.DeleteValue(name, false);
        else key.SetValue(name, commands[0]);
    }
}
