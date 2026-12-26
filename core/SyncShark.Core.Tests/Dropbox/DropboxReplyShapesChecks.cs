using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

/// <summary>A batch reply gives each item its own result, in order, or none at all.</summary>
internal static class DropboxReplyShapesChecks
{
    private const string Made =
        """{".tag":"success","metadata":{".tag":"folder","id":"id:a","path_display":"/A"}}""";

    private static async Task<Outcome[]> Create(string entries, params string[] paths)
    {
        using var http = new HttpClient(new ReplyWire((_, _) =>
            Json($$"""{".tag":"complete","entries":[{{entries}}]}""")));
        return [.. (await Provider(http).CreateFoldersAsync(paths, default)).Select(r => r.Outcome)];
    }

    public static async Task Run()
    {
        const string mixed = Made + """,{".tag":"failure","failure":{".tag":"no_write_permission"}}""";
        Check.Require((await Create(mixed, "/A", "/B"))
            .SequenceEqual([Outcome.Done, Outcome.Permanent]), "mixed batch in order");
        Check.Require((await Create(mixed, "/A", "/B", "/C"))
            .SequenceEqual(Enumerable.Repeat(Outcome.Lost, 3)), "short reply credited");
        Check.Require((await Create(Made + ",null", "/A", "/B"))
            .SequenceEqual(Enumerable.Repeat(Outcome.Lost, 2)), "malformed tail credited prefix");
    }
}
