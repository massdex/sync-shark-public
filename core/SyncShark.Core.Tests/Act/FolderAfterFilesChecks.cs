using System.Reflection;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

/// <summary>A folder on the PC goes after the files in it that go by their own decision, and is not made again in Dropbox meanwhile.</summary>
internal static class FolderAfterFilesChecks
{
    private static readonly string[] Tree = ["top", "top/a.txt", "top/sub", "top/sub/b.txt"];

    public static async Task Run()
    {
        await FirstSync();
        await TouchedFile();
        await Check.All([new(nameof(Unread), Unread), new(nameof(Edited), Edited), new(nameof(EditedSameSize), EditedSameSize), new(nameof(EditedUnseen), EditedUnseen), new(nameof(LeftOut), LeftOut),
            new(nameof(UnreadFolder), UnreadFolder), new(nameof(FilesFirst), FilesFirst), new(nameof(MadeAgain), MadeAgain), new(nameof(FileAlone), FileAlone),
            new(nameof(EmptyFolderUnread), EmptyFolderUnread), new(nameof(DeeperFolderUnread), DeeperFolderUnread), new(nameof(FileUnread), FileUnread), new(nameof(FileNowLink), FileNowLink),
            new(nameof(UnreadBelowLink), UnreadBelowLink), new(nameof(UnreadBesideLink), UnreadBesideLink)]);
    }

    // A first sync with Respect deletes, a folder deleted in Dropbox with all it held: no item has a record.
    private static async Task FirstSync()
    {
        FirstSyncRange whole = new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Scanned: true);
        await using (var pair = await Items.Create(recorded: false, whole))
        {
            await pair.Run(Tree);
            Check.Require(pair.Left.Length == 0 && Tree.All(name => pair.Row(name) == null), "Together: these items stayed: " + string.Join(", ", pair.Left));
        }
        await using (var pair = await Items.Create(recorded: false, whole))
        {
            // The folder is due before its files, as when they do not fit into one turn.
            await pair.Run("top");
            Check.Require(pair.Left.Length == Tree.Length && pair.Row("top") is { LastError: null, Tries: 1 }, "A folder whose files are still to go was removed or reported as kept");
            await pair.Run("top/a.txt", "top/sub/b.txt", "top/sub");
            await pair.Run("top");
            Check.Require(pair.Left.Length == 0, "In turns: these items stayed: " + string.Join(", ", pair.Left));
        }
        await using (var pair = await Items.Create(recorded: false, whole))
        {
            // An empty subfolder that Dropbox had too cannot be read: the folder waits for it.
            await pair.Run("top/a.txt", "top/sub/b.txt");
            await pair.Unread("top/sub");
            await pair.Run("top");
            Check.Require(pair.Left.Length == 2 && pair.Row("top") is { LastError: null, Tries: 1 }, "A folder with an unread subfolder was removed or reported as kept: " + pair.Row("top")?.LastError);
            await pair.Observe("top/sub");
            await pair.Run("top/sub");
            await pair.Run("top");
            Check.Require(pair.Left.Length == 0, "Once the subfolder was read: these items stayed: " + string.Join(", ", pair.Left));
        }
        await using (var pair = await Items.Create(recorded: false, whole))
        {
            // Dropbox never had this one, so it stays and its folder with it.
            await pair.Add("top/new.txt", deleted: false);
            await pair.Run(Tree);
            Check.Require(pair.Left.Order(StringComparer.Ordinal).SequenceEqual(["top", "top/new.txt"]) && pair.Row("top")?.LastError == nameof(TextKey.InfoFolderKept), "A folder with a file only the PC has: " + string.Join(", ", pair.Left));
        }
    }

    // A synced folder deleted in Dropbox: one file got a new time but not a new content, so only its hash tells that it goes too.
    private static async Task TouchedFile()
    {
        await using (var pair = await Items.Create(recorded: true))
        {
            await pair.Touch("top/a.txt");
            await pair.Run("top", "top/a.txt");
            Check.Require(pair.Left.Length == 0, "Together: a touched file kept its deleted folder: " + string.Join(", ", pair.Left));
        }
        await using (var pair = await Items.Create(recorded: true))
        {
            await pair.Touch("top/a.txt");
            await pair.Run("top");
            Check.Require(pair.Row("top") is { Base: not null, LastError: null, Tries: 1 } && pair.Left.Order(StringComparer.Ordinal).SequenceEqual(["top", "top/a.txt"]),
                "A folder lost its record while a file in it was still to be compared");
            await pair.Run("top/a.txt");
            await pair.Run("top");
            Check.Require(pair.Left.Length == 0, "In turns: a touched file kept its deleted folder: " + string.Join(", ", pair.Left));
        }
    }

    // The loop's own turns after "top" with these files was synced: which files are read, what is done and what stays on the PC.
    private static async Task Turned(Func<Loop.SyncedPair, Task> change, string[] read, string[] effects, string[] left, bool rests = true, string? notice = null)
    {
        await using var f = await Loop.SyncedPair.Synced("top/a", "top/b", "top/sub/c");
        var reads = new List<string>();
        f.Files = new ReadFiles(f.Files, reads);
        await change(f);
        await (rests ? f.Settled() : f.Turns());
        Check.Require(reads.Distinct().Order(StringComparer.Ordinal).SequenceEqual(read), $"Read [{string.Join(", ", reads)}], done [{string.Join(", ", f.sent)}]");
        await f.RequireSent(effects);
        var there = Directory.EnumerateFileSystemEntries(f.pair.LocalRoot, "*", SearchOption.AllDirectories).Select(full => PathNames.RelativeUnderLocalRoot(f.pair.LocalRoot, full)!).Order(StringComparer.Ordinal).ToArray();
        Check.Require(there.SequenceEqual(left), "On the PC: " + string.Join(", ", there));
        Check.Require(notice == null || f.Row("top")?.LastError == notice, "The folder has the notice " + f.Row("top")?.LastError);
    }

    private static Task Gone(Loop.SyncedPair f)
    {
        f.cloud.User.Delete("/Parent/top");
        return f.ObserveDropbox();
    }

    // An edit that sets the time of the file, by default to what it was.
    private static async Task Edit(Loop.SyncedPair f, byte[] bytes, int minutes = 0)
    {
        var time = File.GetLastWriteTimeUtc(f.At("top/a"));
        File.WriteAllBytes(f.At("top/a"), bytes);
        File.SetLastWriteTimeUtc(f.At("top/a"), time.AddMinutes(minutes));
        await f.Observe(f.Seen("top/a"));
        await Gone(f);
    }

    private static Task Unread() => Turned(Gone, [], ["DeleteLocal top"], []);

    // The one read is the upload's own.
    private static Task Edited() => Turned(f => Edit(f, [1, 2]), ["top/a"], ["Upload top/a", "DeleteLocal top/b", "DeleteLocal top/sub"], ["top", "top/a"]);

    // The new time alone tells that this one has to be read.
    private static Task EditedSameSize() => Turned(f => Edit(f, [2], minutes: 1), ["top/a"], ["Upload top/a", "DeleteLocal top/b", "DeleteLocal top/sub"], ["top", "top/a"]);

    // Size and time tell nothing, so the edit goes to the bin with its folder.
    private static Task EditedUnseen() => Turned(f => Edit(f, [2]), [], ["DeleteLocal top"], []);

    // A kept folder is new and is made again in Dropbox.
    private static Task LeftOut() => Turned(async f => { await f.Exclude("top/a"); await Gone(f); },
        [], ["DeleteLocal top/b", "DeleteLocal top/sub", "CreateRemoteFolder top"], ["top", "top/a"]);

    // What is in an unread folder waits for that folder to be read, and the folder above it waits too.
    private static Task UnreadFolder() => Turned(async f => { await f.Observe(new LocalSeen("top/sub", LocalFacts.Unread(true))); await Gone(f); },
        [], ["DeleteLocal top/a", "DeleteLocal top/b"], ["top", "top/sub", "top/sub/c"], rests: false);

    // Nothing else is left in the folder that could hold it: the unread item alone keeps it from being made again in Dropbox.
    private static Task EmptyFolderUnread() => FolderUnread("top/sub");
    private static Task DeeperFolderUnread() => FolderUnread("top/mid/sub");

    private static async Task FolderUnread(string unread)
    {
        await using var f = await Loop.SyncedPair.Synced("top/a", unread + "/");
        await f.Observe(new LocalSeen(unread, LocalFacts.Unread(true)));
        await Waits(f, "DeleteLocal top/a");
        await f.Observe(f.Seen(unread));
        await Goes(f);
    }

    // Each try looks at an unread file again, so this one is really refused.
    private static async Task FileUnread()
    {
        await using var f = await Loop.SyncedPair.Synced("top/a", "top/b");
        await f.Observe(new LocalSeen("top/a", LocalFacts.Unread(false, listedId: f.Row("top/a")!.Local!.FileId)));
        await f.Denied("top/a", TestDoubles.AclFixture.MetadataAccess, () => Waits(f, "DeleteLocal top/b"));
        await Goes(f);
    }

    // The folder is deleted in Dropbox: only what can be read goes, and the folder keeps its record without a notice.
    private static async Task Waits(Loop.SyncedPair f, string effect)
    {
        await Gone(f);
        await f.Turns();
        await f.RequireSent([effect]);
        Check.Require(await f.InDropbox("top") == null && f.Row("top") is { Base: not null, LastError: null }, $"The folder did not wait for its unread item: {f.Row("top")}");
    }

    private static async Task Goes(Loop.SyncedPair f)
    {
        await f.Settled();
        Check.Require(!Directory.Exists(f.At("top")) && await f.InDropbox("top") == null && !f.sent.Any(effect => effect.StartsWith("CreateRemoteFolder", StringComparison.Ordinal)),
            "The folder did not go once its item was read: " + string.Join(", ", f.sent));
    }

    // A link is stored as unread and never read, so it does not hold the folder.
    private static Task FileNowLink() => Turned(async f =>
    {
        File.Delete(f.At("top/a"));
        File.CreateSymbolicLink(f.At("top/a"), f.pc.At("target"));
        await f.Observe(f.Seen("top/a"));
        await Gone(f);
    }, [], ["DeleteLocal top/b", "DeleteLocal top/sub", "CreateRemoteFolder top"], ["top", "top/a"], notice: nameof(TextKey.InfoFolderKept));

    // A folder that could not be read is still stored below its parent once that is a link, as a listing never enters a link.
    private static Task UnreadBelowLink() => FolderNowLink("top/sub/leaf/");

    // Its key stands between those of the link and of the folder below it. It is really unread, so it holds the folder.
    private static Task UnreadBesideLink() => FolderNowLink("top/sub/leaf/", "top/sub-b/");

    private static async Task FolderNowLink(params string[] folders)
    {
        await using var f = await Loop.SyncedPair.Synced(folders);
        await f.Observe(new LocalSeen("top/sub/leaf", LocalFacts.Unread(true)));
        Directory.Delete(f.At("top/sub"), recursive: true);
        Directory.CreateSymbolicLink(f.At("top/sub"), Directory.CreateDirectory(f.pc.At("target")).FullName);
        f.cloud.User.Delete("/Parent/top");
        await Loop.UnreadIdentityCheck.Listed(f);
        Check.Require(f.Row("top/sub/leaf") is { Local.Size: -1, Remote: null, Base: not null }, "The listing did not keep the unread folder below the link");
        var held = folders.Length > 1;
        if (held) await f.Observe(new LocalSeen("top/sub-b", LocalFacts.Unread(true)));
        await f.Turns();
        await f.RequireSent(held ? [] : ["CreateRemoteFolder top"]);
        Check.Require(f.Row("top") is { Base: not null } top && top.LastError == (held ? null : nameof(TextKey.InfoFolderKept)), $"The folder above the link: {f.Row("top")}");
        Check.Require(held == await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).AnyAsync(due => due.Key == PathNames.Key("top")), "Only a held folder is tried again");
        Check.Require(new DirectoryInfo(f.At("top/sub")).LinkTarget != null, "The link was touched");
    }

    // Without the deletion of the folder each file is a file deleted alone.
    private static Task FilesFirst() => Turned(async f =>
    {
        f.cloud.User.Delete("/Parent/top");
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("top/a", null), new("top/b", null), new("top/sub/c", null)], null, default);
    }, ["top/a", "top/b", "top/sub/c"], ["DeleteLocal top/a", "DeleteLocal top/b", "DeleteLocal top/sub/c", "DeleteLocal top"], []);

    private static Task MadeAgain() => Turned(async f => { f.cloud.User.Delete("/Parent/top"); f.cloud.User.CreateFolder("/Parent/top"); await f.ObserveDropbox(); },
        ["top/a", "top/b"], ["DeleteLocal top/a", "DeleteLocal top/b", "DeleteLocal top/sub"], ["top"]);

    private static Task FileAlone() => Turned(async f => { f.cloud.User.Delete("/Parent/top/a"); await f.ObserveDropbox(); },
        ["top/a"], ["DeleteLocal top/a"], ["top", "top/b", "top/sub", "top/sub/c"]);

    // The device's files, noting each file whose content is opened.
    private sealed class ReadFiles(ILocalFiles files, List<string> reads) : TestDoubles.PortableNames(files)
    {
        public override LocalReadStream Source(PairDef pair, string path, LocalFacts? expected)
        {
            reads.Add(path);
            return base.Source(pair, path, expected);
        }
    }

    // Real files under one top folder that Dropbox no longer has.
    private sealed class Items : IAsyncDisposable
    {
        private readonly PcUser pc = new();
        private PairDef pair = null!;
        private Db db = null!;
        private Actor actor = null!;
        private readonly HashSet<string> deleted = [];

        internal static async Task<Items> Create(bool recorded, params FirstSyncRange[] ranges)
        {
            var made = new Items();
            made.pair = LocalWalkChecks.Pair(Directory.CreateDirectory(made.pc.At("pair")).FullName) with { Rules = new([], [], FirstSyncs: ranges) };
            made.db = await Db.OpenAsync(made.pc.At("fixture.db"), default);
            await made.db.Pairs.AddAsync(made.pair, default);
            var observed = DispatchProxy.Create<IObservedStore, DeletedNames>();
            ((DeletedNames)(object)observed).Inner = made.db.Observed;
            ((DeletedNames)(object)observed).Keys = made.deleted;
            var provider = new ActorChecks.Provider();
            made.actor = new Actor(made.pair, () => new(made.pair, DriveType.Fixed), observed, made.db.Base, PcUser.Device(made.pc.OwnBin), provider, provider,
                SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
            foreach (var name in Tree) await made.Add(name, deleted: !recorded);
            if (recorded) foreach (var name in Tree)
            {
                var row = made.Row(name)!;
                var folder = row.Local!.IsFolder;
                await made.db.Base.RecordAsync(made.pair.Id, [new(row, RecordKind.Synced, row.Local, new(folder, "id-" + name, folder ? null : "rev", folder ? null : "hash", row.Local.Size, 1), null, null, 0)], default);
                await made.db.Observed.ApplyRemoteAsync(made.pair.Id, [new(name, null)], null, default);
            }
            return made;
        }

        private string Full(string name) => Path.Combine(pair.LocalRoot, name);
        internal ItemRow? Row(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name));
        internal string[] Left => [.. Directory.EnumerateFileSystemEntries(pair.LocalRoot, "*", SearchOption.AllDirectories).Select(full => PathNames.RelativeUnderLocalRoot(pair.LocalRoot, full)!)];
        internal Task Observe(string name) => db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(Full(name)))], null, default);

        internal Task Unread(string name) => db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalFacts.Unread(true))], null, default);

        internal async Task Add(string name, bool deleted)
        {
            if (name.EndsWith(".txt", StringComparison.Ordinal)) File.WriteAllText(Full(name), name); else Directory.CreateDirectory(Full(name));
            if (deleted) this.deleted.Add(PathNames.Key(name));
            await Observe(name);
        }

        internal async Task Touch(string name)
        {
            File.SetLastWriteTimeUtc(Full(name), File.GetLastWriteTimeUtc(Full(name)).AddMinutes(1));
            await Observe(name);
        }

        /// <summary>Deletes these items on the PC in one batch, as the decisions of one turn ask for it.</summary>
        internal Task Run(params string[] names) => actor.RunAsync([.. names.Select(name => new Step(Op.DeleteLocal, Row(name)!))], true, default);

        public async ValueTask DisposeAsync()
        {
            await db.DisposeAsync();
            pc.Dispose();
        }
    }

    /// <summary>The recorded rows with a given answer to which names Dropbox shows as deleted.</summary>
    public class DeletedNames : DispatchProxy
    {
        internal IObservedStore Inner = null!;
        internal IReadOnlySet<string> Keys = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name == nameof(IObservedStore.IsDeletedNameAsync)
            ? Task.FromResult(Keys.Contains((string)args![1]!)) : method.Invoke(Inner, args);
    }
}
