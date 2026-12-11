using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Records the OS actions the path buttons request, without touching the desktop.</summary>
public sealed class RecordingExternalActions : IExternalActions
{
    /// <summary>Local folders asked to open.</summary>
    public List<string> OpenedLocalFolders { get; } = [];

    /// <summary>Dropbox folders asked to open.</summary>
    public List<string> OpenedDropboxFolders { get; } = [];

    /// <summary>Texts copied.</summary>
    public List<string> CopiedTexts { get; } = [];

    /// <inheritdoc />
    public void OpenLocalFolder(string path)
    {
        OpenedLocalFolders.Add(path);
    }

    /// <inheritdoc />
    public void OpenDropboxFolder(string path)
    {
        OpenedDropboxFolders.Add(path);
    }

    /// <inheritdoc />
    public void CopyText(string text)
    {
        CopiedTexts.Add(text);
    }
}
