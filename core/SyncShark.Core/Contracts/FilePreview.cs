namespace SyncShark.Core.Contracts;

/// <summary>Classifies the file formats supported by the account previewer.</summary>
public static class FilePreview
{
    // Dropbox files/get_preview PDF renditions; HTML-only spreadsheet formats are intentionally absent.
    /// <summary>Returns the preview kind for the extension, or null if unsupported.</summary>
    public static string? Kind(string path)=>Path.GetExtension(path).ToLowerInvariant() switch {
        ".pdf"=>"pdf", ".ai" or ".doc" or ".docm" or ".docx" or ".eps" or ".gdoc" or ".gslides" or ".odp" or ".odt" or ".pps" or ".ppsm" or ".ppsx" or ".ppt" or ".pptm" or ".pptx" or ".rtf"=>"document",
        ".mp4" or ".m4v" or ".wmv" or ".avi" or ".mov"=>"video", _=>null };
}
