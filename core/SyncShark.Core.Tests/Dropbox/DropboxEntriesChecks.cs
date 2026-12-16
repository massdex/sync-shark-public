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
    }
}
