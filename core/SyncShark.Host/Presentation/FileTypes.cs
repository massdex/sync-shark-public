using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host.Presentation;

/// <summary>Classifies a recorded extension, without consulting a file or its Windows association.</summary>
public static class FileTypes
{
    /// <summary>The file family of a recorded extension.</summary>
    public static FileGroup FromExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".doc" or ".docx" or ".docm" or ".odt" or ".rtf" or ".pages" => FileGroup.Documents,
        ".xls" or ".xlsx" or ".xlsm" or ".ods" or ".csv" or ".tsv" or ".numbers" => FileGroup.Spreadsheets,
        ".ppt" or ".pptx" or ".pptm" or ".odp" or ".key" => FileGroup.Presentations,
        ".pdf" => FileGroup.Pdf,
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".svg" or ".tif" or ".tiff" or ".heic" or ".bmp" or ".ico" or ".avif" => FileGroup.Images,
        ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" or ".m4v" or ".wmv" => FileGroup.Video,
        ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" or ".aac" or ".wma" or ".opus" => FileGroup.Audio,
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".xz" or ".bz2" => FileGroup.Archives,
        ".json" or ".xml" or ".yaml" or ".yml" or ".toml" or ".ini" or ".txt" or ".md" or ".log" or ".html" or ".css" or ".js" or ".ts" or ".jsx" or ".tsx" or ".cs" or ".c" or ".h" or ".cpp" or ".hpp" or ".py" or ".java" or ".go" or ".rs" or ".sh" or ".ps1" or ".sql" => FileGroup.CodeText,
        _ => FileGroup.Other,
    };
}
