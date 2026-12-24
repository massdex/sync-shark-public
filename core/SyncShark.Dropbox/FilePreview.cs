namespace SyncShark.Dropbox;

/// <summary>Classifies the file formats supported by the account previewer.</summary>
public static class FilePreview
{
    // Dropbox files/get_preview PDF renditions; HTML-only spreadsheet formats are intentionally absent.
    private static readonly Dictionary<string, string> Kinds = Load();
    private static Dictionary<string, string> Load()
    {
        using var formats = EmbeddedJson.Load(typeof(FilePreview).Assembly, ResourceNames.FileThumbnails);
        return formats.RootElement.GetProperty(nameof(FilePreview)).EnumerateObject()
            .SelectMany(kind => kind.Value.EnumerateArray().Select(extension => (Extension: extension.GetString()!, kind.Name))).ToDictionary(x => x.Extension, x => x.Name);
    }
    /// <summary>Returns the preview kind for the extension, or null if unsupported.</summary>
    public static string? Kind(string path) => Kinds.GetValueOrDefault(Path.GetExtension(path).ToLowerInvariant());
}
