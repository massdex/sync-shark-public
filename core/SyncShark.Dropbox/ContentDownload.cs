using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Opens the body of a Dropbox download within the account's transfer slots.</summary>
internal static class ContentDownload
{
    /// <summary>Opens one file revision; another revision under the path is refused.</summary>
    internal static async Task<Stream> DownloadAsync(DropboxApi api, string path, string rev,
        CancellationToken ct) => (await ContentAsync(api, DropboxProtocol.Download, path, rev,
        ct)).Body;
    /// <summary>Opens the content a download route gives for a path.</summary>
    internal static async Task<(Stream Body, long? Size)> ContentAsync(DropboxApi api, string route,
        string path, string? rev, CancellationToken ct)
    {
        var argument = JsonSerializer.Serialize(new
        {
            path = rev == null ? path : DropboxProtocol.RevisionPrefix + rev
        });
        var opened = await OpenAsync(api, route, argument, path, rev, ct, null);
        return (opened.Body, opened.Size);
    }
    /// <summary>Opens any download route; the transfer slot is held until the body ends.</summary>
    internal static async Task<(Stream Body, long? Size, JsonElement? Metadata)> OpenAsync(
        DropboxApi api, string route, string argument,
        string? path, string? rev, CancellationToken ct, Action<DropboxRefusal>? refused)
    {
        Routes.RequireStyle(route, Routes.Style.Download);
        if (Routes.PolicyOf(route) != Routes.Policy.Read)
            throw new ArgumentException(nameof(route));
        var slot = await api.Limiter.Transfers.AdmitAsync(ct).ConfigureAwait(false);
        try
        {
            var response = (await api.SendAsync(route, argument, null, 1, ct, path,
                refused, whole: refused != null).ConfigureAwait(false)).Response!;
            try
            {
                JsonElement? metadata = rev != null || path == null && response.Headers.Contains(
                    DropboxProtocol.ResultHeader)
                    ? JsonSerializer.Deserialize<JsonElement>(
                        response.Headers.GetValues(DropboxProtocol.ResultHeader).Single()) : null;
                if (rev != null && DropboxEntries.Required(metadata!.Value,
                    DropboxProtocol.Rev) != rev)
                    throw new ItemFailedException(path!, TextKey.DownloadRevisionMismatch, null);
                var size = response.Content.Headers.ContentLength;
                return (ResponseStream.Open(response,
                    await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), ct,
                    outcome => { api.Limiter.Transfers.Finished(
                        outcome == ResponseStream.BodyOutcome.Completed); slot.Dispose(); }), size,
                        metadata);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }
}
