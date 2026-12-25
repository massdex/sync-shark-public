using System.Collections;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Store;

/// <summary>A Save of many folders and a page of many moves read each asked folder and each move a fixed number of times, however many there
/// are. Folders in each other, the deepest move, an item that stayed and a copy keep their meaning.</summary>
internal static class ManyFoldersChecks
{
    private const int Few = 10, Many = 100;

    internal static async Task Run(string path, string root)
    {
        Moves();
        await using var db = await Db.OpenAsync(path, default);
        Task Add(string p, params FirstSyncRange[] ranges) =>
            db.Pairs.AddAsync(new(p, "Pair A", root, "", "dropbox", "account", new([], [], FirstSyncs: ranges), null, null), default);

        async Task<long> Asked(int folders)
        {
            var p = "asked" + folders;
            await Add(p);
            await db.Observed.ApplyLocalAsync(p, [.. Enumerable.Range(1, folders).Select(i => new LocalSeen($"Folder{i}/file", new(false, i, 1, 1)))], null, default);
            var keys = new Counted<string>([.. Enumerable.Range(1, folders).Select(i => PathNames.Key("Folder" + i))]);
            Check.Require(db.Pairs.StillToSync(p, keys).Count == folders, "A folder with a new file does not wait");
            return keys.Reads;
        }
        Linear("asked folders", await Asked(Few), await Asked(Many));

        await Add("nested", new FirstSyncRange("Scan/Here", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything));
        await db.Observed.ApplyLocalAsync("nested", [new("Top/In/file", new(false, 1, 1, 1))], null, default);
        string[] asked = ["Top", "Top/In", "Top/In/Deep", "Beside", "Scan", "Scan/Here/Deep", "Scans"];
        var waits = db.Pairs.StillToSync("nested", [.. asked.Select(PathNames.Key)]);
        Check.Require(waits.SetEquals(new[] { "Top", "Top/In", "Scan", "Scan/Here/Deep" }.Select(PathNames.Key)), "Folders in each other wait wrongly: " + string.Join(", ", waits));
    }

    private static void Moves()
    {
        static (string Key, string From, string To, bool Copy) Move(string from, string to, bool copy = false) => (PathNames.Key(from), from, to, copy);
        static string[]? Left(string rule, params (string Key, string From, string To, bool Copy)[] moves) =>
            new PairRules([new(rule)], []).FollowMoves(moves)?.Exclusions.Select(e => e.Path).ToArray();

        // One left-out folder got a new name, the ones beside it stayed.
        static long Followed(int folders)
        {
            var names = Enumerable.Range(1, folders).Select(i => "Parent/Out" + i).ToArray();
            var moves = new Counted<(string Key, string From, string To, bool Copy)>([.. names.Select((name, i) => Move(name, i == 0 ? "Parent/New" : name))]);
            var next = new PairRules([.. names.Select(name => new Exclusion(name))], []).FollowMoves(moves);
            Check.Require(next?.Exclusions.Select(e => e.Path).SequenceEqual(names.Skip(1).Prepend("Parent/New")) == true, "The rules did not follow the one move");
            return moves.Reads;
        }
        Linear("moves", Followed(Few), Followed(Many));

        const string Rule = "Top/In/Out";
        Check.Require(Left(Rule, Move("Top", "New"), Move("Top/In", "Other")) is ["Other/Out"], "A rule did not follow the deepest move above it");
        Check.Require(Left(Rule, Move("Top", "New"), Move("Top/In", "Top/In")) == null, "A rule left an item that stayed");
        Check.Require(Left(Rule, Move("Top", "New"), Move(Rule, "Copy", copy: true)) is ["New/In/Out", "Copy"], "A copy did not leave the rule to the move above it");
    }

    private static void Linear(string what, long few, long many)
    {
        Console.WriteLine($"Reads of {what}: {Few}={few} {Many}={many}");
        Check.Require(few > 0 && many * Few == few * Many, $"The reads of {what} grow faster than their number: {few} -> {many}");
    }

    /// <summary>A list that counts how many entries are read from it.</summary>
    private sealed class Counted<T>(T[] items) : IReadOnlyList<T>
    {
        internal long Reads { get; private set; }
        public int Count => items.Length;
        public T this[int index] { get { Reads++; return items[index]; } }
        public IEnumerator<T> GetEnumerator()
        {
            foreach (var item in items) { Reads++; yield return item; }
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
