namespace SyncShark.Cli.Shared.Api;

/// <summary>The same file families identify filter choices and unassociated file glyphs.</summary>
public enum FileGroup
{
    /// <summary>Word processing files.</summary>
    Documents,
    /// <summary>Spreadsheet files.</summary>
    Spreadsheets,
    /// <summary>Slide decks.</summary>
    Presentations,
    /// <summary>Portable documents.</summary>
    Pdf,
    /// <summary>Image files.</summary>
    Images,
    /// <summary>Video files.</summary>
    Video,
    /// <summary>Audio files.</summary>
    Audio,
    /// <summary>Archive files.</summary>
    Archives,
    /// <summary>Source and text files.</summary>
    CodeText,
    /// <summary>Other files.</summary>
    Other,
    /// <summary>Folder entries.</summary>
    Folders,
}
