using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class DropboxListingChecks
{
    public static Task Run() => Check.Within("the recovered listing", Recovers);

    private static async Task Recovers(CancellationToken stop)
    {
        var routes = new List<string?>();
        using var http = new HttpClient(new ReplyWire(async (r, ct) =>
        {
            routes.Add(Routes.NameOf(r.RequestUri));
            if (routes.Count > 1)
                Check.Require((await r.Content!.ReadAsStringAsync(ct)) == "{\"cursor\":\"one\"}",
                    "retry changed cursor");
            if (routes.Count == 2)
                throw new ApplicationException("temporary fixture failure");
            if (routes.Count == 3)
                return await Json("{\"entries\":[");
            if (routes.Count == 4)
                return await Json("{}");
            return await Json(routes.Count == 1 ?
            """{"entries":[],"cursor":"one","has_more":true}""" : """{"entries":[{".tag":"folder","id":"f","path_display":"/A/B"}],"cursor":"two","has_more":false}""");
        }));
        var cursors = new List<string>();
        await foreach (var page in Provider(http).ListAsync("/A", false, stop))
        {
            cursors.Add(page.Cursor);
            if (!page.HasMore)
                Check.Require(page.Entries is [{ Path: "/A/B" }],
                    "listing did not deliver the recovered page");
        }
        Check.Require(cursors.SequenceEqual(new[] { "one", "two" })
            && routes.SequenceEqual(new[] { "files/list_folder",
            "files/list_folder/continue", "files/list_folder/continue",
            "files/list_folder/continue", "files/list_folder/continue" }),
            "empty page lost or per-item read");
    }
}
