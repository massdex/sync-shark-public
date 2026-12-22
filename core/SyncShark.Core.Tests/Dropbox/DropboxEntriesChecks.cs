using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxEntriesChecks
{
    public static async Task Run()
    {
        using var http = new HttpClient(new ReplyWire((_, _) => Json("""{"entries":[{".tag":"file","id":"a","path_display":"/First","rev":"r","size":3,"client_modified":"1970-01-01T00:00:07Z"},{".tag":"deleted","path_display":"/Gone"},{".tag":"file","id":"b","path_display":"/Unknown"},{".tag":"file","id":"c","path_display":"/Export","is_downloadable":false}],"cursor":"end","has_more":false}""")));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        using var written = new HttpClient(new ReplyWire((_, _) => Json("""{"metadata":{".tag":"folder","id":"id:f","path_display":"/Café"}}""")));
        var provider = Provider(written);
        Check.Require((await provider.CreateFoldersAsync(["/Cafe\u0301"], stop.Token)).Single().Outcome == Outcome.Done &&
            (await provider.CreateFoldersAsync(["/Other"], stop.Token)).Single().Outcome == Outcome.Lost, "Equivalent or unrelated provider reply was misclassified");
        var page = await Provider(http).ListAsync("", true, stop.Token).SingleAsync();
        Check.Require(page.Entries is [{ Facts: { Modified: 7, Size: 3, Rev: "r" } }, { Facts: null }, { Facts.Size: -1 }, { Facts.Size: RemoteFacts.NonDownloadable }], "unknown entry became absent or time lost");
        await ControlCharacters(stop.Token);
    }

    // Both listing routes hand over every name as Dropbox spells it, beside an ordinary file.
    private static async Task ControlCharacters(CancellationToken ct)
    {
        using var http = new HttpClient(new ReplyWire((request, _) => Json(Routes.NameOf(request.RequestUri) == DropboxProtocol.ListFolder
            ? """{"entries":[{".tag":"file","id":"a","path_display":"/P/a\tb"},{".tag":"file","id":"b","path_display":"/P/a\nb"},{".tag":"folder","id":"c","path_display":"/P/a\u0001b"},{".tag":"file","id":"d","path_display":"/P/a\u0001b/child"},{".tag":"file","id":"e","path_display":"/P/ordinary"}],"cursor":"next","has_more":true}"""
            : """{"entries":[{".tag":"deleted","path_display":"/P/a\tb"},{".tag":"file","id":"f","path_display":"/P/a\u007fb"},{".tag":"file","id":"g","path_display":"/P/a\u0085b"}],"cursor":"end","has_more":false}""")));
        var pages = await Provider(http).ChildrenAsync("/P", ct, retry: false).ToArrayAsync(ct);
        Check.Require(pages.Select(p => p.Entries.Count).SequenceEqual([5, 3]) && pages.SelectMany(p => p.Entries).Select(e => (e.Path, e.Facts?.Id)).SequenceEqual(new (string, string?)[] {
            ("/P/a\tb", "a"), ("/P/a\nb", "b"), ("/P/a\u0001b", "c"), ("/P/a\u0001b/child", "d"), ("/P/ordinary", "e"),
            ("/P/a\tb", null), ("/P/a\u007fb", "f"), ("/P/a\u0085b", "g") }), "A listed name with a control character was lost or changed");
    }
}
