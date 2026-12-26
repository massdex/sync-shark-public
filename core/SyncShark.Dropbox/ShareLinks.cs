using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;
namespace SyncShark.Dropbox;

/// <summary>Obtains the web links of a file or folder.</summary>
internal static class ShareLinks
{
    /// <summary>Returns a temporary Dropbox URL for playback.</summary>
    internal static async Task<string> VideoLink(DropboxApi scope, string path,
        CancellationToken ct)
    {
        var reply = await scope.CallJsonAsync(TemporaryLink, JsonSerializer.Serialize(new
        {
            path
        }), ct);
        return HttpsLink(reply, DropboxProtocol.Link);
    }

    // Copy link is addressed by path; an item that takes this name can receive the link instead.
    /// <summary>Obtains a Dropbox sharing link or its provider failure.</summary>
    internal static async Task<(string? Link, WriteResult? Failure)> Link(DropboxApi scope,
        string path, CancellationToken ct)
    {
        string? cursor = null;
        do
        {
            var argument = cursor == null ? JsonSerializer.Serialize(new
            {
                path,
                direct_only = true
            }) : JsonSerializer.Serialize(new
            {
                cursor
            });
            var page = await scope.CallJsonAsync(ListLinks, argument, ct);
            foreach (var link in page.GetProperty(Links).EnumerateArray())
                return (HttpsLink(link, LinkUrl), null);
            cursor = page.GetProperty(HasMore).GetBoolean() ? DropboxEntries.Required(page,
                Cursor) : null;
        } while (cursor != null);
        var (reply, failure) = await scope.WriteAsync(CreateLink, JsonSerializer.Serialize(new
        {
            path
        }), null, ct);
        if (failure != null)
            return (null, failure);
        try
        {
            return (HttpsLink(reply, LinkUrl), null);
        }
        catch (InvalidDataException e)
        {
            return (null, scope.Unclear(CreateLink, DropboxErrors.Answer(e)));
        }
    }
    private static string HttpsLink(JsonElement body, string field) =>
        Uri.TryCreate(DropboxEntries.Required(body, field), UriKind.Absolute, out var link)
        && link.Scheme == Uri.UriSchemeHttps ? link.AbsoluteUri : throw new InvalidDataException();
}
