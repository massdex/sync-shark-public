using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Loop;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Dropbox;
using SyncShark.Host;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Host;

/// <summary>A real name that starts like a respelled one keeps its own Dropbox address, and a respelled path never becomes one. Every request here is the real one.</summary>
internal static class MarkedNamesCheck
{
    private const string First = "?:A.pdf", Second = "?:?:A.pdf", Unusable = @"b\c.pdf", UnusableImage = @"b\c.png", Image = "image.png";

    private static string Entry(string tag, string path, string id) => JsonSerializer.Serialize(new Dictionary<string, object> {
        [".tag"] = tag, ["id"] = id, ["path_display"] = path, ["rev"] = "rev" + id, ["size"] = 1, ["client_modified"] = "2000-01-01T00:00:00Z" });
    private static IEnumerable<string> Sent(JsonElement argument) => argument.ValueKind switch {
        JsonValueKind.Object => argument.EnumerateObject().SelectMany(p => p.Value.ValueKind == JsonValueKind.String ? p.Name.EndsWith("path", StringComparison.Ordinal) ? [p.Value.GetString()!] : [] : Sent(p.Value)),
        JsonValueKind.Array => argument.EnumerateArray().SelectMany(e => e.ValueKind == JsonValueKind.String ? [e.GetString()!] : Sent(e)),
        _ => [] };

    // The Files page: each row goes back by the name it was shown under.
    public static async Task Run()
    {
        var sent = new List<string>(); var names = new[] { First, Second, Unusable, UnusableImage, Image };
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri)!;
            var body = request.Headers.TryGetValues(DropboxProtocol.ArgHeader, out var header) ? header.Single() : await request.Content!.ReadAsStringAsync(ct);
            using var argument = JsonDocument.Parse(body); sent.AddRange(Sent(argument.RootElement));
            if (route == DropboxProtocol.ListFolder)
                return await Json($$"""{"entries":[{{string.Join(',', names.Select(n => Entry("file", "/" + n, n)))}}],"cursor":"end","has_more":false}""");
            if (route == DropboxProtocol.GetMetadata) return await Json(Entry("file", sent[^1], sent[^1].TrimStart('/')));
            if (route == DropboxProtocol.ListLinks) return await Json("""{"links":[{"url":"https://example.invalid/item"}],"has_more":false}""");
            if (route == DropboxProtocol.Thumbnails) return await Json("""{"entries":[{".tag":"success","thumbnail":"AQ=="}]}""");
            var content = await Json("x");
            content.Headers.Add("Dropbox-API-Result", JsonSerializer.Serialize(new { rev = sent[^1].Split(':', 2)[^1] }));
            return content;
        }));
        var scope = BoundApi(http, TimeProvider.System).WithFixedToken("fixture", "42"); var provider = new DropboxProvider(scope, new Dispatcher(scope));
        await using var fixture = new HostContractChecks.Fixture(_ => provider, accountFiles: provider);
        await fixture.Start(); var root = fixture.Folder.FullName; var commands = new Commands(root, scope, fixture.Commands.Credentials);
        var account = Connections.CreateConnectionId("fixture-account"); commands.Connections.SetConnected(root, ref root, account, true);
        var api = new HostApi(fixture.Host, commands);
        var shown = new List<string>(); var pictures = new List<string>();
        Check.Require((await api.Call("folder.children", new FolderChildren(null, null, "", Account: account), default, page => {
            shown.AddRange(page.EnumerateArray().Select(row => row.GetProperty("name").GetString()!));
            pictures.AddRange(page.Deserialize<FolderChild[]>(ApiWire.Json)!.Where(row => row.Thumbnail).Select(row => row.Name)); return Task.CompletedTask; })).IsOk() && shown.Count == names.Length, "The folder was not listed");
        async Task<string> Act(string method, object input)
        {
            sent.Clear();
            var reply = await api.Call(method, input, default, _ => Task.CompletedTask);
            return $"{reply.Status}: {string.Join(' ', sent)}";
        }
        foreach (var i in new[] { 0, 1 })
        {
            var link = await Act("item.link", new ItemLink(account, [shown[i]])); var preview = await Act("item.preview", new ItemPreview(account, shown[i]));
            Check.Require(link == $"ok: /{names[i]}" && preview == $"ok: /{names[i]} rev:rev{names[i]}", $"{names[i]} was linked as {link} and previewed as {preview}");
        }
        foreach (var (method, input) in new (string, object)[] { ("item.link", new ItemLink(account, [shown[2]])), ("item.preview", new ItemPreview(account, shown[2])),
            ("item.stat", new ItemStat(account, Path: shown[2])), ("item.revisions", new ItemRevisions(account, shown[2])), ("folder.children", new FolderChildren(null, null, shown[2], Account: account)),
            ("folder.create", new CreateFolder(account, shown[2], "New")) })
        {
            sent.Clear(); var reply = await api.Call(method, input, default, _ => Task.CompletedTask);
            Check.Require(reply is { Status: ApiResult.Invalid } && reply.ShownReason() == Text.Get(TextKey.FailNameForbidden) && sent.Count == 0, $"{method} of an unusable item answered {reply} and sent {string.Join(' ', sent)}");
        }
        Check.Require(pictures.SequenceEqual([Image]) && await Act("item.thumbnails", new ItemThumbnails(account, [.. pictures], ThumbnailSize.List)) == $"ok: /{Image}",
            "An unusable image was asked for or took the others' thumbnails");
    }

    // A device that can hold such names makes and renames folders; one that has a respelled name gets its notice, and what is in it waits.
    public static async Task Folders()
    {
        const string made = "?:D", ordinary = "ordinary", renamed = "?:E", unusable = "?:..", inside = unusable + "/in";
        using var pc = new Convergence.PcUser(); var (pair, _) = await RepairChecks.Bound(pc);
        var sent = new List<string>(); int relists = 0;
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            using var argument = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)); string[] paths = [.. Sent(argument.RootElement)]; sent.AddRange(paths);
            return await Json(Routes.NameOf(request.RequestUri) == DropboxProtocol.CreateFolderBatch
                ? $$"""{".tag":"complete","entries":[{{string.Join(',', paths.Select(p => $$"""{".tag":"success","metadata":{{Entry("folder", p, "id:" + p)}}}"""))}}]}"""
                : $$"""{"metadata":{{Entry("folder", paths[^1], "id:" + paths[0])}}}""");
        }));
        var provider = Provider(http);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), new PortableNames(), default); await db.Pairs.AddAsync(pair, default);
        var actor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base, new PortableNames(), provider, provider, SettingsParser.Load(), new RepairChecks.Log(), TimeProvider.System, () => relists++);
        ItemRow Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path))!;
        Step Decide(string path) => Decider.For(new(Row(path), null, DateTimeOffset.UtcNow, null, false, null, null, SettingsParser.Load().CaseRenameSuffix));
        Task Local(params LocalSeen[] seen) => db.Observed.ApplyLocalAsync(pair.Id, seen, null, default);
        await Local(new(made, new(true, 1, 0, 1)), new(ordinary, new(true, 2, 0, 1)), new(unusable, new(true, 3, 0, 1)), new(inside, new(true, 4, 0, 1)));
        await actor.RunAsync([Decide(made), Decide(ordinary), Decide(unusable), Decide(inside)], true, default);
        await actor.RunAsync([Decide(inside)], true, default);
        Check.Require(sent.Order().SequenceEqual(new[] { "/Parent/" + made, "/Parent/" + ordinary }.Order()) && relists == 0, $"The new folders were sent as {string.Join(' ', sent)}, with {relists} relists");
        Check.Require(new[] { made, ordinary }.All(p => Row(p) is { Base.IsFolder: true, Remote.IsFolder: true, LastError: null }), "A folder Dropbox made was not recorded");
        Check.Require(Row(unusable).LastError == nameof(TextKey.FailNameForbidden) && Row(inside) is { Base: null, LastError: null }, "A folder with a respelled name was not noticed, or what is in it did not wait");
        sent.Clear();
        await Local(new(ordinary, null), new(renamed, new(true, 2, 0, 1)));
        await actor.RunAsync([Decider.ForMove(Row(ordinary), Row(renamed), Side.Local, false).Move!], true, default);
        Check.Require(sent.SequenceEqual(["/Parent/" + ordinary, "/Parent/" + renamed]) && Row(renamed) is { Base.IsFolder: true, Remote.IsFolder: true, LastError: null },
            $"The renamed folder was sent as {string.Join(' ', sent)} or not recorded");
    }
}
