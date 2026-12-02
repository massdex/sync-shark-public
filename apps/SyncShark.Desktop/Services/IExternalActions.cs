namespace Massdex.SyncShark.Desktop.Services;

/// <summary>OS actions the path buttons use; kept behind an interface so tests never touch the desktop.</summary>
public interface IExternalActions
{
    /// <summary>Opens a local folder in Explorer when it exists.</summary>
    void OpenLocalFolder(string path);

    /// <summary>Opens a Dropbox folder; this offline build never reaches the network.</summary>
    void OpenDropboxFolder(string path);

    /// <summary>Copies text to the clipboard.</summary>
    void CopyText(string text);
}
