namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The four ignore-rule kinds the host validates (engine: IgnoreRule).</summary>
public enum IgnoreRuleKind
{
    /// <summary>Match a file extension.</summary>
    FileExtension,

    /// <summary>Match a file name.</summary>
    FileName,

    /// <summary>Match a folder name.</summary>
    FolderName,

    /// <summary>Match a file name prefix.</summary>
    FileNamePrefix,
}
