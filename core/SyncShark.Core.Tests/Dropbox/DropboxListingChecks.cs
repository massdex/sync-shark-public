using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxListingChecks
{
    public static async Task Run()
    {
        var routes = new List<string?>();
        using var http = new HttpClient(new ReplyWire((r, _) => { routes.Add(Routes.NameOf(r.RequestUri)); return Json(routes.Count == 1 ?
            """{"entries":[],"cursor":"one","has_more":true}""" : """{"entries":[{".tag":"folder","id":"f","path_display":"/A/B"}],"cursor":"two","has_more":false}"""); }));
        var cursors = new List<string>(); await foreach (var page in Provider(http).ListAsync("/A", false, default)) cursors.Add(page.Cursor);
        Check.Require(cursors.SequenceEqual(new[]{"one","two"}) && routes.SequenceEqual(new[]{DropboxProtocol.ListFolder,DropboxProtocol.ListFolderContinue}), "empty page lost or per-item read");
    }
}
