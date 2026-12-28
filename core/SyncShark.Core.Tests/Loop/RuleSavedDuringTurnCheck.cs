using System.Text.Json;
using SyncShark.Core.Act;
using SyncShark.Core.Tests.Act;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A Save during planning, a folder check or a Dropbox request changes what the rest of that turn may take away.</summary>
internal static class RuleSavedDuringTurnCheck
{
    private const string Folder = "F", Child = "F/a", Other = "other";

    public static Task Run() => Check.All(
        new("whole local folder", () => LocalFolder(false)), new("refused local look", () => LocalFolder(true)),
        new(nameof(RemoteFolder), RemoteFolder), new("last child", () => LastChild(false)), new("empty look", () => LastChild(true)),
        new("sync again before delete", () => DuringHash(true)), new("unrelated Save", () => DuringHash(false)),
        new("second part", () => RemoteFiles(false)), new("second half", () => RemoteFiles(true)),
        new("free destination", () => DuringOpen(false)), new("occupied destination", () => DuringOpen(true)));

    // A left-out name makes the actor look on disk. A negative answer must not start a walk under the old decision either.
    private static async Task LocalFolder(bool occupied)
    {
        await using var f = await SyncedPair.Synced(occupied ? Child : Folder + "/");
        await f.Exclude("F/absent");
        var look = new FolderAgainstFileCheck.LooksAt(f.pc.Files, Folder, () => Task.Run(() => f.Exclude(Other)).GetAwaiter().GetResult());
        f.Files = look;
        f.cloud.User.Delete("/Parent/F"); await f.ObserveDropbox();
        await f.Turns();
        Check.Require(look.Count == 1 && Directory.Exists(f.At(Folder)) && (!occupied || File.Exists(f.At(Child))) &&
            f.Row(Folder) is { LastError: null, Base: not null } && f.sent.Count == 0, "The old folder decision ran after the look: " + string.Join(", ", f.sent));
    }

    private static async Task RemoteFolder()
    {
        await using var f = await SyncedPair.Synced(Child);
        var before = await f.InDropbox(Folder);
        Directory.Delete(f.At(Folder), true); await f.Observe(f.Seen(Child), f.Seen(Folder));
        var looked = false;
        f.Reader = new ActorChecks.Provider { Fresh = before, BeforeFresh = async () => { await f.Exclude(Child); looked = true; } };
        await f.Turns();
        Check.Require(looked && await f.InDropbox(Folder) == before && await f.InDropbox(Child) != null && f.sent.Count == 0,
            "A folder went despite a Save during its last identity check");
    }

    private static async Task LastChild(bool afterLook)
    {
        await using var f = await SyncedPair.Synced();
        await f.Range(FirstRunPolicy.DropboxWins, OneSidePolicy.MatchExactly);
        Directory.CreateDirectory(f.At(Folder)); File.WriteAllBytes(f.At(Child), [1]);
        await f.Observe(f.Seen(Folder), f.Seen(Child));
        var saved = false;
        void Save() { Task.Run(() => f.Exclude(Other)).GetAwaiter().GetResult(); saved = true; }
        f.Files = afterLook ? new FolderAgainstFileCheck.LooksAt(f.pc.Files, Folder, Save)
            : new BinInOtherStorage(f.pc.Files, path => { if (path == Child) Save(); });
        await f.Turns();
        Check.Require(saved && Directory.Exists(f.At(Folder)) && !File.Exists(f.At(Child)) && f.Row(Folder) is { LastError: null },
            "The emptied folder followed the already started file into the bin");
    }

    private static async Task DuringHash(bool again)
    {
        await using var f = await SyncedPair.Synced(Child, Other);
        f.Files = f.pc.Files;
        f.cloud.User.Delete("/Parent/" + Child); await f.ObserveDropbox();
        var previous = PairActivitySlot.Current.Value;
        var saved = false;
        PairActivitySlot.Current.Value = new(() =>
        {
            if (saved || PairActivitySlot.Current.Value?.Operation is not { Kind: PairActivityKind.ReadFile, ReadPath: Child }) return;
            saved = true;
            Task.Run(() => again ? FolderAgainstFileCheck.Choose(f, Folder, true) : f.Exclude(Other)).GetAwaiter().GetResult();
        });
        try { await f.Turns(); }
        finally { PairActivitySlot.Current.Value = previous; }
        Check.Require(saved && File.Exists(f.At(Child)) && f.sent.Count == 0 && f.failed.Count == 0, $"Saved {saved}, sent {string.Join(", ", f.sent)}, failed {string.Join(", ", f.failed)} after hashing");
        if (again) await MovedIntoRangeCheck.Listed(f, f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Single());
        await MovedAcrossPagesCheck.Retried(f);
        await f.RequireSent([(again ? "Upload " : "DeleteLocal ") + Child]);
        Check.Require(File.Exists(f.At(Child)) == again && (await f.InDropbox(Child) != null) == again &&
            !await f.db.Notices.NoticesAsync(f.pair.Id, default).AnyAsync(), "The next turn did not honour the choice quietly");
    }

    private static async Task DuringOpen(bool occupied)
    {
        await using var f = await SyncedPair.Synced(occupied ? [Child, Other] : [Folder + "/", Other]);
        f.Files = f.pc.Files;
        if (occupied) f.cloud.User.Edit("/Parent/" + Child, [2, 3]); else f.cloud.User.Create("/Parent/" + Child, [2, 3]);
        await f.ObserveDropbox();
        var reader = new PairLoopChecks.Reader(f.cloud) { BeforeDownloadAsync = _ => f.Exclude(Other) }; f.Reader = reader;
        await f.Turns();
        Check.Require(reader.Calls[nameof(IRemoteReader.DownloadAsync)] == 1 && (occupied ? File.ReadAllBytes(f.At(Child)) is [1] : File.ReadAllBytes(f.At(Child)) is [2, 3]),
            "A queued replacement started or a free download was held");
    }

    // A first sync takes this Dropbox folder apart. The first successful request finishes while Save publishes; no later one may be sent.
    private static async Task RemoteFiles(bool split)
    {
        await using var f = await SyncedPair.Synced();
        await f.Range(FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly);
        var count = split ? 2 : Routes.MaxEntries(DropboxProtocol.DeleteBatch) + 1;
        var names = Enumerable.Range(0, count).Select(i => "F/" + i).Order(StringComparer.Ordinal).ToArray();
        var folder = f.cloud.User.CreateFolder("/Parent/F");
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new(Folder, folder), .. names.Select(n => new RemoteSeen(n, f.cloud.User.Create("/Parent/" + n, [1])))], null, default);
        var sent = new List<string>();
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var batch = Routes.NameOf(request.RequestUri) == DropboxProtocol.DeleteBatch;
            if (batch && split) return new(System.Net.HttpStatusCode.Conflict) { Content = new StringContent("""{"error_summary":"too_many_files/","error":{".tag":"too_many_files"}}""") };
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            JsonElement[] rows = batch ? [.. body.RootElement.GetProperty("entries").EnumerateArray()] : [body.RootElement];
            var entries = new List<object>();
            foreach (var row in rows)
            {
                var path = row.GetProperty("path").GetString()!;
                sent.Add(path); f.cloud.User.Delete(path);
                entries.Add(new Dictionary<string, object> { [".tag"] = "success", ["metadata"] = new { path_display = path } });
            }
            await f.Exclude(names[^1]);
            return await Json(batch ? JsonSerializer.Serialize(new Dictionary<string, object> { [".tag"] = "complete", ["entries"] = entries })
                : JsonSerializer.Serialize(new { metadata = new { path_display = sent[^1] } }));
        }));
        // The file wins over the new folder. Only the folder is due; its children are sent together by its walk.
        File.WriteAllBytes(f.At(Folder), [2]); await f.Observe(f.Seen(Folder));
        var actor = new Actor(f.pair, () => f.Published, f.db.Observed, f.db.Base, f.Files, f.cloud, Provider(http),
            SettingsParser.Load(), new RepairChecks.Log(), TimeProvider.System, () => { }, savedScope: f.Saved);
        await actor.RunAsync([new(Op.DeleteRemote, f.Row(Folder)!)], true, default);
        Check.Require(sent.SequenceEqual(names[..^1].Select(n => "/Parent/" + n)) && await f.InDropbox(names[^1]) != null &&
            await f.InDropbox(Folder) != null && f.Row(names[^1]) is { Remote: not null, LastError: null }, $"Sent {sent.Count} of {count} files, last {sent.LastOrDefault()}, expected only the first request");
    }
}
