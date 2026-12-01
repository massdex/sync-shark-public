using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DeletedHistoryChecks
{
    public static async Task Run()
    {
        var root = CheckArguments.Parse(Environment.GetCommandLineArgs()[1..]).Root;
        var fixtures = Path.Combine(root, "core", "SyncShark.Core.Tests", "Dropbox", "Fixtures");
        await CheckRecording(fixtures, "deleted", "/Parent/Child/a.txt");
        await CheckRecording(fixtures, "moved", "/Parent/Child/b.txt");
    }

    private static async Task CheckRecording(string fixtures, string name, string oldPath)
    {
        var json = await File.ReadAllTextAsync(Path.Combine(fixtures, $"list-revisions-{name}.json"));
        var calls = 0;
        using var http = new HttpClient(new ReplyWire(async (request, ct) => {
            calls++;
            var arg = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            Check.Require(Routes.NameOf(request.RequestUri) == DropboxProtocol.ListRevisions &&
                arg.GetProperty("path").GetString() == oldPath && arg.GetProperty("mode").GetString() == "path" &&
                arg.GetProperty("limit").GetInt32() == 1, $"{name}: expected a path-mode history head");
            return await Json(json);
        }));

        // Both recordings describe absence at the old path, not the fate of the file's identity.
        var expected = new DeletionRecord(true, new DateTimeOffset(2000, 1, 1, 0, 0, 1, TimeSpan.Zero), new string('0', 64));
        var actual = await Provider(http).LastDeletionAsync(oldPath, default);
        Check.Require(calls == 1 && actual == expected, $"{name}: expected the recorded deletion flag, server time and retained hash");
    }
}
