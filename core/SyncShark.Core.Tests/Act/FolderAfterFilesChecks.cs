using System.Reflection;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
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
        private Task Observe(string name) => db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(Full(name)))], null, default);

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
