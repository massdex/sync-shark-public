namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Records the OS actions the path buttons request, without touching the desktop.</summary>
public sealed class RecordingExternalActions : IExternalActions
{
    /// <summary>Local folders asked to open.</summary>
    public List<string> OpenedLocalFolders { get; } = [];

    /// <summary>Links asked to open.</summary>
    public List<string> OpenedLinks { get; } = [];

    /// <summary>What Windows does with a link after it was asked; a test lets it fail here.</summary>
    public Action Launch { get; set; } = () => { };

    /// <summary>Texts copied.</summary>
    public List<string> CopiedTexts { get; } = [];

    /// <inheritdoc />
    public void OpenLocalFolder(string path)
    {
        OpenedLocalFolders.Add(path);
    }

    /// <inheritdoc />
    public void OpenLink(string path)
    {
        OpenedLinks.Add(path);
        Launch();
    }

    /// <inheritdoc />
    public void CopyText(string text)
    {
        CopiedTexts.Add(text);
    }
}
