namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The first-sync choice the host accepts when a pair is created (engine: FirstRunPolicy).</summary>
public enum FirstSyncRule
{
    /// <summary>The newest copy wins.</summary>
    NewestWins,

    /// <summary>This PC wins.</summary>
    ThisPcWins,

    /// <summary>Dropbox wins.</summary>
    DropboxWins,
}
