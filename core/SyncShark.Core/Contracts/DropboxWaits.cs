namespace SyncShark.Core.Contracts;

/// <summary>Counts one pair's Dropbox rate-limit waits; the provider synchronizes access on the pair's activity slot.</summary>
public sealed class DropboxWaits
{
    /// <summary>Number of active rate-limit waits tracked by the provider.</summary>
    public long WaitToken { get; set; }
}
