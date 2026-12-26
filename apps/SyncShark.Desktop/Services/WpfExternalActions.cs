using System.Diagnostics;
using SyncShark.Cli.Shared;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Opens local and web locations or copies text using Windows.</summary>
public sealed class WpfExternalActions : IExternalActions
{
    private readonly Action<ProcessStartInfo> start;

    /// <summary>Opens through Windows.</summary>
    public WpfExternalActions() : this(request => Process.Start(request)) { }

    internal WpfExternalActions(Action<ProcessStartInfo> start) => this.start = start;

    /// <summary>Opens the PC folder in Explorer when it exists.</summary>
    public void OpenLocalFolder(string path)
    {
        var select=File.Exists(path);
        if (!select && !Directory.Exists(path))
        {
            LogFiles.Result(nameof(OpenLocalFolder),ApiResult.Faults.Absent);
            MessageBox.Show(ClientText.Format(ClientKey.FolderNotOnDevice, Text.DesktopText.Device), ClientText.Get(ClientKey.AppTitle),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Open(nameof(OpenLocalFolder),new ProcessStartInfo("explorer.exe", (select ? "/select," : string.Empty) + "\"" + path + "\"")
        {
            UseShellExecute = true,
        });
    }

    /// <inheritdoc />
    public void OpenLink(string link) => Open(LinkName(link),new ProcessStartInfo(link) { UseShellExecute = true });

    /// <summary>The Windows page of installed apps.</summary>
    public static string InstalledApps => ClientText.Get(ClientKey.InstalledAppsPage);

    /// <summary>The name of a link's kind in the log: the action the user chose.</summary>
    private static string LinkName(string link) =>
        link == InstalledApps ? nameof(ClientKey.InstalledApps)
        : link == DropboxFolderLink.Account ? nameof(ClientKey.ManageDropbox)
        : link == DropboxFolderLink.Deleted ? nameof(ClientKey.FilesDeletedWebsite)
        : link.StartsWith(DropboxFolderLink.Home, StringComparison.Ordinal) ? nameof(ClientKey.FilesOnline)
        : nameof(OpenLink);

    private void Open(string action,ProcessStartInfo request)
    {
        start(request);
        LogFiles.Result(action,LogFiles.Requested);
    }

    /// <summary>Copies nonempty text to the clipboard and reports clipboard contention.</summary>
    public ApiResult CopyText(IReadOnlyList<string> lines)
    {
        var text = string.Join(Environment.NewLine, lines);
        if (string.IsNullOrEmpty(text))
        {
            LogFiles.Result(nameof(ClientKey.Copy),ApiResult.Faults.Invalid);
            return new(ApiResult.Faults.Invalid);
        }

        try
        {
            Clipboard.SetText(text);
            LogFiles.Result(nameof(ClientKey.Copy),ApiResult.Success.Status);
            return ApiResult.Success;
        }
        catch (ExternalException error)
        {
            LogFiles.Report(nameof(ClientKey.Copy),error);
            var reason = ClientText.Get(ClientKey.ClipboardBusy);
            MessageBox.Show(reason, ClientText.Get(ClientKey.AppTitle),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return new(ApiResult.Faults.Unavailable, Reason: reason);
        }
    }
}
