using System.Reflection;
using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

/// <summary>How many recorded rows a deletion on the PC reads: each parent once for its files, and the items below a child folder only for that folder.</summary>
internal static class DeletionReadChecks
{
    /// <summary>Files deleted together ask for each of their parents once, however many files there are.</summary>
    public static async Task SharedParents()
    {
        foreach (var files in new[] { 3, 6 })
        {
            var names = Enumerable.Range(0, files).Select(n => $"top/sub/{n}.txt").ToArray();
            await using var pair = await SyncedFiles.Create(["top", "top/sub", .. names]);
            foreach (var name in names) await pair.Observe(name, null);
            await pair.Run(names);
            Check.Require(names.All(name => !File.Exists(pair.Full(name))) && pair.Counted.Reads == 2,
                $"{files} files asked {pair.Counted.Reads} times for their two parents");
        }
    }

    /// <summary>A folder taken apart because of one new file in it reads each item of its child folders once.</summary>
    public static async Task ChildFolders()
    {
        var rows = new List<int>();
        foreach (var files in new[] { 4, 8 })
        {
            var names = Enumerable.Range(0, files).Select(n => $"top/sub/{n}.txt").ToArray();
            await using var pair = await SyncedFiles.Create(["top", "top/b.txt", "top/sub", .. names, "top/z.txt"]);
            File.WriteAllText(pair.Full("top/a new.txt"), "never synced");
            await pair.Observe("top/a new.txt", null);
            foreach (var name in new[] { "top", "top/b.txt", "top/sub", "top/z.txt" }.Concat(names)) await pair.Observe(name, null);
            await pair.Run("top");
            Check.Require(File.Exists(pair.Full("top/a new.txt")) && !Directory.Exists(pair.Full("top/sub")) && !File.Exists(pair.Full("top/b.txt")) && !File.Exists(pair.Full("top/z.txt")),
                "The new file did not stay alone in its folder");
            rows.Add(pair.Counted.Rows);
        }
        Check.Require(rows[1] - rows[0] == 4, $"Four more files in a child folder cost {rows[1] - rows[0]} more rows");
    }

    // A synced pair on real files, whose reads of recorded rows are counted.
    private sealed class SyncedFiles : IAsyncDisposable
    {
        private readonly PcUser pc = new();
        private readonly ActorChecks.Provider provider = new();
        private PairDef pair = null!;
        private Db db = null!;
        private Actor actor = null!;
        internal CountedRows Counted { get; private set; } = null!;

        internal static async Task<SyncedFiles> Create(string[] names)
        {
            var made = new SyncedFiles();
            made.pair = LocalWalkChecks.Pair(Directory.CreateDirectory(made.pc.At("pair")).FullName);
            made.db = await Db.OpenAsync(made.pc.At("fixture.db"), default);
            await made.db.Pairs.AddAsync(made.pair, default);
            var observed = DispatchProxy.Create<IObservedStore, CountedRows>();
            made.Counted = (CountedRows)(object)observed;
            made.Counted.Inner = made.db.Observed;
            made.actor = new Actor(made.pair, () => new(made.pair, DriveType.Fixed), observed, made.db.Base, PcUser.Device(), made.provider, made.provider,
                SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
            foreach (var name in names)
            {
                var folder = !name.EndsWith(".txt", StringComparison.Ordinal);
                if (folder) Directory.CreateDirectory(made.Full(name)); else File.WriteAllText(made.Full(name), name);
                await made.Observe(name, new(folder, "id-" + name, folder ? null : "rev", folder ? null : "hash", folder ? 0 : 1, 1));
                var row = made.Row(name);
                await made.db.Base.RecordAsync(made.pair.Id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
            }
            return made;
        }

        internal string Full(string name) => Path.Combine(pair.LocalRoot, name);
        internal ItemRow Row(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))!;

        internal async Task Observe(string name, RemoteFacts? remote)
        {
            await db.Observed.ApplyLocalAsync(pair.Id, [new(name, SyncShark.Core.LocalFeed.LocalStat.Read(Full(name)))], null, default);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, remote)], null, default);
        }

        /// <summary>Deletes these items on the PC in one batch.</summary>
        internal Task Run(params string[] names) => actor.RunAsync([.. names.Select(name => new Step(Op.DeleteLocal, Row(name)))], true, default);

        public async ValueTask DisposeAsync()
        {
            await db.DisposeAsync();
            pc.Dispose();
        }
    }

    /// <summary>The recorded rows, counting each read of a subtree and each row it delivers.</summary>
    public class CountedRows : DispatchProxy
    {
        internal IObservedStore Inner = null!;
        internal int Reads, Rows;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var answer = method!.Invoke(Inner, args);
            if (method.Name != nameof(IObservedStore.SubtreeAsync)) return answer;
            Reads++;
            return ((IAsyncEnumerable<ItemRow>)answer!).Select(row => { Rows++; return row; });
        }
    }
}
