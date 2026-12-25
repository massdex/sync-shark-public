using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Host;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Loop;

/// <summary>An item on the PC whose name Windows or the store cannot use, as another tool can make it, gets its own notice; everything else goes on.</summary>
internal static class UnusableLocalNamesCheck
{
    // A reserved name, a name that Windows would shorten to its neighbour "a", and a folder of that kind with a file in it.
    private const string Reserved = "CON.txt", Dotted = "a.", Folder = "b.", Child = Folder + "/x";
    private static readonly string[] Refused = [Reserved, Dotted, Child];

    public static Task Run() => Check.All([.. new Func<Task>[] { Live, Listed, Renamed, NotStorable, RenamedNotStorable, Unregistered, SyncsAgain, KeptInDropboxThenSyncsAgain }.Select(check => new Check(check.Method.Name, check))]);

    private static Task Live() => Made(f => f.Journal(async observed => { Make(f); await observed(); await f.Turns(); }));

    private static Task Listed() => Made(async f => { Make(f); await UnreadIdentityCheck.Listed(f); await f.Turns(); });

    private static async Task Made(Func<SyncedPair, Task> observe)
    {
        await using var f = await SyncedPair.Synced("kept");
        try
        {
            await observe(f);
            await f.RequireSent(["Upload a", "Upload ordinary", "CreateRemoteFolder " + Folder], "kept");
            foreach (var name in Refused) Noticed(f, name);
            Check.Require(f.Row(Dotted)!.Local!.FileId != f.Row("a")!.Local!.FileId, "The name with a final dot was read as its neighbour");
        }
        finally { Remove(f); }
    }

    // A synced file gets such a name: Dropbox follows, nothing is deleted there.
    private static async Task Renamed()
    {
        await using var f = await SyncedPair.Synced("a");
        var original = (await f.InDropbox("a"))!;
        try
        {
            await f.Journal(async observed => { File.Move(f.At("a"), Exact(f, Dotted)); await observed(); await f.Turns(); });
            await f.RequireSent(["MoveRemote " + Dotted], Dotted);
            Check.Require((await f.InDropbox(Dotted))!.Id == original.Id && await f.InDropbox("a") == null, "The renamed file lost its history in Dropbox");
        }
        finally { Remove(f); }
    }

    // A name that no stored path may hold, as another device can report it, is recorded, noticed and forgotten with its item.
    private static async Task NotStorable()
    {
        const string name = "x\0y";
        await using var f = await SyncedPair.Synced("kept");
        File.WriteAllBytes(f.At("ordinary"), [2]);
        await f.Observe(new(name, new(false, 7, 1, 1)), f.Seen("ordinary"));
        await f.Turns();
        await f.RequireSent(["Upload ordinary"], "kept");
        Noticed(f, RelativePaths.StoredPath(name));
        await f.Observe(new LocalSeen(name, null));
        await f.Turns();
        Check.Require(f.Row(RelativePaths.StoredPath(name)) == null, "The notice stayed after its item was deleted");
    }

    // A synced file gets such a name on the device: it was not renamed in Dropbox, so its notice does not say so.
    private static async Task RenamedNotStorable()
    {
        const string name = "x\0y";
        await using var f = await SyncedPair.Synced("a");
        await f.Observe(new("a", null), new(name, f.Seen("a").Facts));
        await f.Turns();
        await f.RequireSent([], "a");
        Noticed(f, "a");
        var (reason, renamed) = SavedNotice.Read(f.Row("a")!.LastError);
        var shown = SyncShark.Host.Render.Reason(f.pair, reason, "a", renamed);
        Check.Require(renamed == RelativePaths.StoredPath(name) && shown == Text.Get(TextKey.FailNameForbidden), $"A rename on the device to {renamed} was noticed as: {shown}");
    }

    // Windows takes an online-only file off the PC when its pair loses its registration. One with such a name cannot be put back: the pair
    // starts all the same, Dropbox keeps the file, and its notice comes. While the file is still there, its record stays.
    private static async Task Unregistered()
    {
        await using var f = await SyncedPair.Synced("a", "kept");
        var actor = new Actor(f.pair, () => new(f.db.Pairs.Find(f.pair.Id)!), f.db.Observed, f.db.Base, PcUser.Device(), f.cloud, f.cloud,
            SettingsParser.Load(), new RepairChecks.Log(), TimeProvider.System, () => { });
        try
        {
            File.Move(f.At("a"), Exact(f, Dotted));
            await f.Observe(new("a", null), new(Dotted, LocalStat.Read(Exact(f, Dotted))));
            await f.Turns();
            await f.RequireSent(["MoveRemote " + Dotted], Dotted);
            await f.Observe(new LocalSeen(Dotted, f.Row(Dotted)!.Local! with { Cloud = LocalFacts.Unpinned }));
            await actor.RestoreAsync(default);
            Check.Require(f.Row(Dotted)!.Base != null, "A file that is still on the PC lost its record");
            File.Delete(Exact(f, Dotted));
            await actor.RestoreAsync(default);
            await f.Observe(new LocalSeen(Dotted, null));
            await f.Turns();
            await f.RequireSent([], Dotted, "kept");
            Noticed(f, Dotted);
        }
        finally { Remove(f); }
    }

    // Folders with names the PC cannot have, and a file with a name another tool made on it, sync again: each gets its notice or stays as it
    // is, the other items go on and each first sync ends. The file is there, so Match exactly does not delete it in Dropbox.
    private static async Task SyncsAgain()
    {
        string[] folders = ["n:1", @"n\2"];
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        var reserved = @"\\?\" + Path.Join(pair.LocalRoot, Reserved);
        foreach (var folder in folders) { cloud.User.CreateFolder("/Parent/" + folder); cloud.User.Create($"/Parent/{folder}/child", [1]); }
        cloud.User.Create("/Parent/ordinary", [2]); cloud.User.Create("/Parent/" + Reserved, [1]);
        File.WriteAllBytes(reserved, [1]);
        try
        {
            string[] stored = [.. folders.Select(RelativePaths.StoredPath)];
            pair = pair with { Rules = pair.Rules with { FirstSyncs = [.. stored.Select(p => new FirstSyncRange(p, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)),
                new(Reserved, FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly)] } };
            using var stop = new CancellationTokenSource(Check.HangLimit);
            await using var db = await Db.OpenAsync(pc.At("fixture.db"), stop.Token); await db.Pairs.AddAsync(pair, stop.Token);
            string? Reason(string path) => SavedNotice.Read(db.Pairs.VisibleNotice(pair.Id, path)?.LastError).Reason;
            await ListedNamesCheck.Running(pair, db, cloud, new RepairChecks.Log(), stop, (_, until) => until(() => File.Exists(pc.At("pair/ordinary")) &&
                stored.All(p => Reason(p) == nameof(TextKey.FailNameForbidden)) && db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0));
            Check.Require(File.Exists(reserved) && cloud.Snapshot("/Parent").Entries.Any(e => e.Path == "/Parent/" + Reserved), "A file with a reserved name was deleted on one side");
        }
        finally { File.Delete(reserved); }
    }

    // Files only Dropbox has are set to Only in Dropbox at their notices and then synced again; after that the app restarts.
    private static async Task KeptInDropboxThenSyncsAgain()
    {
        const string reason = nameof(TextKey.FailNameForbidden), name = "Names";
        string[] unusable = [Reserved, "n:1.txt"];
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await ExclusionLoopChecks.Synced(f, name, "kept");
        string InDropbox(string path) => $"/{name}/{path}";
        var made = unusable.Select(path => f.Cloud.User.Create(InDropbox(path), [1])).ToArray();
        PairRules Rules() => ExclusionLoopChecks.Pair(f, pair.Id).Rules;
        Notice[] Notices() => [.. f.Host.Store!.Pairs.NoticesAsync(pair.Id, default).ToBlockingEnumerable()];
        bool OneNoticeEach() => Notices().Select(n => (n.Path, n.Error)).Order().SequenceEqual(unusable.Select(path => ((string?)path, reason)).Order());
        // A new file on each side reaches the other one, and each unusable name has its one notice.
        async Task GoesOn(string step)
        {
            f.Cloud.User.Create(InDropbox("down" + step), [2]); File.WriteAllBytes(Path.Combine(pc, "up" + step), [3]);
            await Check.Within(step + ": the other items sync and each name has one notice", async ct =>
            {
                while (!(File.Exists(Path.Combine(pc, "down" + step)) && (await f.Cloud.ReadOneAsync(InDropbox("up" + step), ct)).Facts != null &&
                    Rules().FirstSyncs.Count == 0 && ExclusionLoopChecks.Idle(f, pair.Id) && OneNoticeEach())) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
            }, state: () => $"first syncs {Rules().FirstSyncs.Count}, notices {string.Join(", ", Notices().Select(n => n.Path + " " + n.Error))}, PC {string.Join(", ", Directory.EnumerateFiles(pc).Select(Path.GetFileName))}");
            for (var i = 0; i < unusable.Length; i++)
                Check.Require((await f.Cloud.ReadOneAsync(InDropbox(unusable[i]), default)).Facts == made[i], $"{step}: {unusable[i]} was changed or deleted in Dropbox");
        }
        await GoesOn("Reported");
        await new FolderStatesSave(f.Host).SaveFolders(ExclusionLoopChecks.Pair(f, pair.Id), [.. unusable.Select(path => new FolderStateChange(path, FolderStateChange.DropboxOnly, Notice: reason, Outcome: FolderStateOutcome.None))], false, default);
        await ExclusionLoopChecks.Until(() => Rules() is { Removals.Count: 0, Exclusions.Count: 2 } && Notices().Length == 0, "the names are only in Dropbox");
        foreach (var path in unusable) await ExclusionLoopChecks.Save(f, pair.Id, path, FolderStateChange.Synced);
        await GoesOn("SyncedAgain");
        await f.Restart();
        await GoesOn("Restarted");
    }

    private static void Noticed(SyncedPair f, string path)
    {
        var notice = f.db.Pairs.VisibleNotice(f.pair.Id, path)?.LastError;
        Check.Require(SavedNotice.Read(notice).Reason == nameof(TextKey.FailNameForbidden), $"{path} was noticed as {notice ?? "nothing"}");
    }

    // Only the extended form of a path reaches these names.
    private static string Exact(SyncedPair f, string path) => @"\\?\" + Path.Join(f.pair.LocalRoot, path.Replace('/', '\\'));

    private static void Make(SyncedPair f)
    {
        Directory.CreateDirectory(Exact(f, Folder));
        foreach (var name in Refused) File.WriteAllBytes(Exact(f, name), [1]);
        File.WriteAllBytes(f.At("a"), [1, 2]);
        File.WriteAllBytes(f.At("ordinary"), [2]);
    }

    // The fixture's own cleanup cannot reach these names.
    private static void Remove(SyncedPair f)
    {
        foreach (var name in Refused) if (File.Exists(Exact(f, name))) File.Delete(Exact(f, name));
        if (Directory.Exists(Exact(f, Folder))) Directory.Delete(Exact(f, Folder));
    }
}
