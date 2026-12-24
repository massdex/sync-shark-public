#nullable enable
using Android.App;

namespace SyncShark.Android.Update;

/// <summary>Frozen proof for the selected download, independent of later feed results.</summary>
internal sealed record UpdateJob(long Id, AndroidRelease Asset, string Destination, bool InstallWhenReady, int? Session = null, bool Failed = false)
{
    // Android DownloadManager.getLocalUri returns null before the provider allocates a file and after failure.
    internal bool Matches(long id, string? url, string? destination, DownloadStatus status) => Id == id && Asset.Url == url &&
        (Destination == destination || destination == null && status != DownloadStatus.Successful);
    internal bool Launch(UpdateDownloadState? sample) => !Failed && InstallWhenReady && sample?.Id == Id && sample.Complete;
    internal bool CanSubmit(UpdateJob? selected, bool complete, bool permitted) => !Failed && selected == this && complete && permitted;
}
