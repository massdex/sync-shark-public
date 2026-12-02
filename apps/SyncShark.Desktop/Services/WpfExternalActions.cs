using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Explorer, clipboard and the deliberately offline Dropbox action.</summary>
public sealed class WpfExternalActions : IExternalActions
{
    /// <inheritdoc />
    /// <summary>Opens the PC folder in Explorer when it exists.</summary>
    public void OpenLocalFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            MessageBox.Show(DesktopText.Get("FolderNotOnPc"), DesktopText.Get("AppTitle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"")
        {
            UseShellExecute = true,
        });
    }

    /// <inheritdoc />
    /// <summary>Explains the offline limitation instead of navigating to a provider.</summary>
    public void OpenDropboxFolder(string path)
    {
        // This build does not open network links. Copy link works offline from DropboxFolderLink.
        MessageBox.Show(DesktopText.Get("DropboxOpenDisabled"), DesktopText.Get("AppTitle"),
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <inheritdoc />
    /// <summary>Copies nonempty text to the clipboard and reports clipboard contention.</summary>
    public void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            MessageBox.Show(DesktopText.Get("ClipboardBusy"), DesktopText.Get("AppTitle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
