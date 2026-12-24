using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class DropboxEntriesChecks
{
    public static Task Run() => Check.Within("the listed and written entries", Entries);

    private static async Task Entries(CancellationToken ct)
    {
        using var http = new HttpClient(
            new ReplyWire((_, _) =>
            Json("""{"entries":[{".tag":"file","id":"a","path_display":"/First","rev":"r","size":3,"client_modified":"1970-01-01T00:00:07Z"},{".tag":"deleted","path_display":"/Gone"},{".tag":"file","id":"b","path_display":"/Unknown"},{".tag":"file","id":"c","path_display":"/Export","is_downloadable":false}],"cursor":"end","has_more":false}""")));
        using var written = new HttpClient(
            new ReplyWire((_, _) =>
            Json("""{"metadata":{".tag":"folder","id":"id:f","path_display":"/Café"}}""")));
        var provider = Provider(written);
        Check.Require((await provider.CreateFoldersAsync(["/Cafe\u0301"], ct))
            .Single().Outcome == Outcome.Done &&
            (await provider.CreateFoldersAsync(["/Other"], ct))
                .Single().Outcome == Outcome.Lost,
                "Equivalent or unrelated provider reply was misclassified");
        var page = await Provider(http).ListAsync("", true, ct).SingleAsync();
        Check.Require(page.Entries is [{ Facts: { Modified: 7, Size: 3, Rev: "r" } },
            { Facts: null }, { Facts.Size: -1 }, { Facts.Size: RemoteFacts.NonDownloadable }],
            "unknown entry became absent or time lost");
        await ControlCharacters(ct);
        await Misplaced(ct);
    }

    // The full listing, the listing of one folder and the change feed take the whole page: a path
    // that is no place is one entry among the others. A lookup by that spelling never says the item
    // is gone.
    private static async Task Misplaced(CancellationToken ct)
    {
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((_, _) =>
        {
            calls++;
            return Json("""{"entries":[{".tag":"folder","id":"a","path_display":"/P/a//b"},{".tag":"file","id":"b","path_display":"/P/a/./b"},{".tag":"file","id":"c","path_display":"/P/ordinary"},{".tag":"deleted","path_display":"/P/a/../b"},{".tag":"deleted","path_display":"/P/"},{".tag":"file","id":"d","path_display":"/P/a\\b"},{".tag":"file","id":"e","path_display":"/P/a\u0000b"},{".tag":"file","id":"f","path_display":"/P/a\u0001b"},{".tag":"file","id":"g","path_display":"/P/last"}],"cursor":"end","has_more":false}""");
        }));
        var provider = Provider(http);
        foreach (var (way, read) in new (string, Func<Task<RemotePage[]>>)[] {
            ("full listing", async () => await provider.ListAsync("/P", true, ct).ToArrayAsync(ct)),
            ("listing of one folder",
                async () => await provider.ChildrenAsync("/P", ct, retry: false).ToArrayAsync(ct)),
            ("change feed",
                async () => new[] { await provider.ContinueAsync("next", ct, retry: false) }) })
        {
            var page = (await read()).Single();
            Check.Require(page.Cursor == "end" && page.Entries.Select(e => (e.Path, e.Facts?.Id))
                .SequenceEqual(new (string, string?)[] {
                ("/P/a/?:/b", "a"), ("/P/a/?:./b", "b"), ("/P/ordinary", "c"),
                ("/P/a/?:../b", null), ("/P/?:", null), ("/P/?:a%92b", "d"), ("/P/?:a%00b", "e"),
                ("/P/a\u0001b", "f"), ("/P/last", "g") }),
                "A listed path that is no place was lost or changed: " + way);
        }
        calls = 0;
        Check.Require((await provider.ReadOneAsync("/P/a/?:../b", ct)).Facts is { Size: -1 }
            && calls == 0,
            "Asked Dropbox for a path it does not have, or took the item for deleted");
        using var rootless = new HttpClient(new ReplyWire((_, _) =>
            Json("""{"entries":[{".tag":"deleted","path_display":"a/b"}],"cursor":"end","has_more":false}""")));
        try
        {
            await Provider(rootless).ChildrenAsync("", ct, retry: false).ToArrayAsync(ct);
            throw new Exception("accepted a path without a root");
        }
        catch (InvalidDataException) { }
    }

    // Both listing routes hand over every name as Dropbox spells it, beside an ordinary file.
    private static async Task ControlCharacters(CancellationToken ct)
    {
        using var http = new HttpClient(
            new ReplyWire((request, _) =>
            Json(Routes.NameOf(request.RequestUri) == DropboxProtocol.ListFolder
            ? """{"entries":[{".tag":"file","id":"a","path_display":"/P/a\tb"},{".tag":"file","id":"b","path_display":"/P/a\nb"},{".tag":"folder","id":"c","path_display":"/P/a\u0001b"},{".tag":"file","id":"d","path_display":"/P/a\u0001b/child"},{".tag":"file","id":"e","path_display":"/P/ordinary"}],"cursor":"next","has_more":true}"""
            : """{"entries":[{".tag":"deleted","path_display":"/P/a\tb"},{".tag":"file","id":"f","path_display":"/P/a\u007fb"},{".tag":"file","id":"g","path_display":"/P/a\u0085b"}],"cursor":"end","has_more":false}""")));
        var pages = await Provider(http).ChildrenAsync("/P", ct, retry: false).ToArrayAsync(ct);
        Check.Require(pages.Select(p => p.Entries.Count).SequenceEqual([5, 3])
            && pages.SelectMany(p => p.Entries).Select(e => (e.Path, e.Facts?.Id))
            .SequenceEqual(new (string, string?)[] {
            ("/P/a\tb", "a"), ("/P/a\nb", "b"), ("/P/a\u0001b", "c"), ("/P/a\u0001b/child", "d"),
                ("/P/ordinary", "e"),
            ("/P/a\tb", null), ("/P/a\u007fb", "f"), ("/P/a\u0085b", "g") }),
                "A listed name with a control character was lost or changed");
    }
}
