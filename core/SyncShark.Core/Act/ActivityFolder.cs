using System.Runtime.CompilerServices;

namespace SyncShark.Core.Act;

/// <summary>Every call to the Dropbox folder that holds the history of the user's devices, in the home space that <see cref="IAccountFiles.ForHome"/> gives.
/// The caller builds each path from checked IDs. One instance follows one folder at a time, because its reader keeps the pause Dropbox asked for.</summary>
public sealed class ActivityFolder((IRemoteReader Reader, IRemoteWriter Writer) home)
{
    /// <summary>What a write adds to the time of a file; zero before Dropbox's clock was measured.</summary>
    public TimeSpan ClockOffset => home.Reader.Clock?.Offset ?? TimeSpan.Zero;

    /// <summary>The pages of what lies directly in the folder, handed on as they come; none when there is no such folder.
    /// The cursor of the last page is the place from which <see cref="FollowAsync"/> goes on, but only when that page says that nothing more follows: a folder can go away between two pages.
    /// With <paramref name="retry"/> a lost connection is waited out, as a feed does; without it the failure is thrown.</summary>
    public async IAsyncEnumerable<RemotePage> ListAsync(string folder, bool retry, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var pages = home.Reader.ChildrenAsync(folder, ct, retry).GetAsyncEnumerator(ct);
        while (true)
        {
            try { if (!await pages.MoveNextAsync()) yield break; }
            catch (FileNotFoundException) { yield break; }
            yield return pages.Current;
        }
    }

    /// <summary>The requested file version, or none if the exact name is absent.</summary>
    public async Task<RemoteFacts?> FindAsync(string path, CancellationToken ct)
    {
        var item = await home.Reader.ReadOneAsync(path, ct);
        return PathNames.Name(item.Path) == PathNames.Name(path) && item.Facts is { Rev: not null } ? item.Facts : null;
    }

    private (long Received, TimeSpan Duration) pause;

    /// <summary>Wait once for the viewer, surfacing connection loss and preserving the requested pause between polls.</summary>
    public async Task<bool> ChangedAsync(string cursor, TimeProvider clock, CancellationToken ct)
    {
        if (pause.Duration > TimeSpan.Zero)
            await ClockWait.WaitAsync(pause.Duration - clock.GetElapsedTime(pause.Received), clock, ct);
        var (changed, backoff) = await ((IRemoteBrowser)home.Reader).Poll(cursor, ct);
        pause = (clock.GetTimestamp(), backoff.GetValueOrDefault());
        return changed;
    }

    /// <summary>Read the viewer's changes after the wait, without waiting out an outage or hiding a cursor reset.</summary>
    public IAsyncEnumerable<RemotePage> Changes(string cursor, CancellationToken ct) => ((IRemoteBrowser)home.Reader).Changes(cursor, ct);

    /// <summary>Waits for one held connection to end and hands on the pages of what changed since the place; one empty page with the same place when Dropbox ended it without a change.
    /// When Dropbox no longer knows the place or the folder, the folder is listed again, so an entry of a page already handed on can come twice.</summary>
    public async IAsyncEnumerable<RemotePage> FollowAsync(string folder, string cursor, [EnumeratorCancellation] CancellationToken ct)
    {
        RemotePage? page = null;
        do
        {
            try
            {
                page = page != null || await home.Reader.WaitForChangeAsync(cursor, ct)
                    ? await home.Reader.ContinueAsync(page?.Cursor ?? cursor, ct) : new([], cursor, false);
            }
            catch (Exception e) when (e is ListingCursorResetException or FileNotFoundException) { page = null; }
            if (page != null) yield return page;
        } while (page is { HasMore: true });
        if (page == null) await foreach (var listed in ListAsync(folder, retry: true, ct)) yield return listed;
    }

    /// <summary>Reads the listed version of a file into an empty stage, fails unless its content is the listed one, and leaves the stage at its start.</summary>
    public async Task DownloadAsync(string path, RemoteFacts listed, FileStream stage, CancellationToken ct)
    {
        await using var body = await home.Reader.DownloadAsync(path, listed.Rev ?? throw new ItemFailedException(path, TextKey.FailRemoteUnreadable, null), ct);
        using var hash = home.Reader.NewHash();
        await ContentDigest.VerifyBody(path, listed.Size, listed.Hash!, body, hash, stage, ct);
    }

    /// <summary>Whether the listed file has exactly this content.</summary>
    public async Task<bool> HoldsAsync(RemoteFacts listed, byte[] content, CancellationToken ct)
    {
        using var hash = home.Reader.NewHash();
        return await ContentDigest.Matches(new MemoryStream(content), hash, listed.Hash, ct);
    }

    /// <summary>Writes a file over the version named, or as a new file when none is named; Dropbox refuses it when something else is there.</summary>
    public async Task<WriteResult> WriteAsync(string path, byte[] content, DateTimeOffset written, string? version, CancellationToken ct) =>
        (await home.Writer.UploadAsync([new(new MemoryStream(content), path, version, new(false, default, content.Length, written.UtcTicks))], ct)).Single();

    /// <summary>Deletes files, each only in the version named.</summary>
    public Task<IReadOnlyList<WriteResult>> DeleteAsync(IEnumerable<(string Path, string Version)> files, CancellationToken ct) =>
        home.Writer.DeleteAsync([.. files.Select(file => new DeleteItem(file.Path, file.Version))], ct);
}
