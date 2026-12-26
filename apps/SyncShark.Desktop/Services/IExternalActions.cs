namespace Massdex.SyncShark.Desktop.Services;

/// <summary>OS actions the path buttons use; kept behind an interface so tests never touch the desktop.</summary>
public interface IExternalActions
{
    /// <summary>Opens a local folder in Explorer when it exists.</summary>
    void OpenLocalFolder(string path);

    /// <summary>Opens a link with its registered Windows handler.</summary>
    void OpenLink(string link);

    /// <summary>Copies text to the clipboard.</summary>
    void CopyText(string text) => CopyText([text]);

    /// <summary>Copies lines to the clipboard and answers whether it took them, with the reason the user was told when it did not.</summary>
    ApiResult CopyText(IReadOnlyList<string> lines);
}
