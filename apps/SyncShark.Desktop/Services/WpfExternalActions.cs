using System.Diagnostics;
using SyncShark.Cli.Shared;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Opens local and web locations or copies text using Windows.</summary>
public sealed class WpfExternalActions : IExternalActions
{
    /// <inheritdoc />
    /// <summary>Opens the PC folder in Explorer when it exists.</summary>
    public void OpenLocalFolder(string path)
    {
        var select=File.Exists(path);
        if (!select && !Directory.Exists(path))
        {
            LogFiles.Result(nameof(OpenLocalFolder),ApiResult.Faults.Absent);
            MessageBox.Show(DesktopText.Get("FolderNotOnPc"), DesktopText.Get("AppTitle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Open(nameof(OpenLocalFolder),new ProcessStartInfo("explorer.exe", (select ? "/select," : string.Empty) + "\"" + path + "\"")
        {
            UseShellExecute = true,
        });
    }

    /// <inheritdoc />
    public void OpenLink(string link) => Open(nameof(ClientKey.OpenRemoteFolder),new ProcessStartInfo(link) { UseShellExecute = true });
    private static void Open(string action,ProcessStartInfo request) {
        try { Process.Start(request); LogFiles.Result(action,LogFiles.Requested); }
        catch (Exception error) { LogFiles.Result(action,error.GetType().Name); throw; }
    }

    // The host owns the unsuffixed Run value. Only inspect or change the Desktop value.
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly string StartupName = Path.GetFileNameWithoutExtension(global::SyncShark.Cli.Shared.InstallerNames.DesktopExecutable);
    private static string DesktopCommand => "\"" + Path.Combine(AppContext.BaseDirectory, global::SyncShark.Cli.Shared.InstallerNames.DesktopExecutable) + "\"";
    // The tray switch comes from the launch contract (ExplorerMenu/contract.json) that setup's registration also reads.
    private static string StartupCommand => DesktopCommand + " " + DesktopLaunch.TrayArgument;

    private static bool IsDesktopStartup(object? value) => value is string command &&
        (string.Equals(command, StartupCommand, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, DesktopCommand, StringComparison.OrdinalIgnoreCase));

    internal static bool StartsWithWindows(string runKey)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey);
        return IsDesktopStartup(key?.GetValue(StartupName));
    }

    internal static void SetStartWithWindows(bool enabled, string runKey)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKey);
        if (key.GetValue(StartupName) is { } existing && !IsDesktopStartup(existing))
            throw new InvalidOperationException(ClientText.Get(ClientKey.StartupEntryInUse));
        if (enabled) key.SetValue(StartupName, StartupCommand);
        else key.DeleteValue(StartupName, false);
    }

    /// <inheritdoc />
    /// <summary>Copies nonempty text to the clipboard and reports clipboard contention.</summary>
    public void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            LogFiles.Result(nameof(ClientKey.Copy),ApiResult.Faults.Invalid); return;
        }

        try
        {
            Clipboard.SetText(text); LogFiles.Result(nameof(ClientKey.Copy),ApiResult.Success.Status);
        }
        catch (ExternalException error)
        {
            LogFiles.Result(nameof(ClientKey.Copy),error.GetType().Name);
            MessageBox.Show(DesktopText.Get("ClipboardBusy"), DesktopText.Get("AppTitle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error) { LogFiles.Result(nameof(ClientKey.Copy),error.GetType().Name); throw; }
    }
}
