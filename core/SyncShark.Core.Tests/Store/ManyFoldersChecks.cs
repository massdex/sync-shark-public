using System.Collections;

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
        // Once to find the folders that a scan still waits for, once to look up the folder of each waiting item.
        Linear("asked folders", 2, await Asked(Few), await Asked(Many));

        await Add("nested", new FirstSyncRange("Scan/Here", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything));
        await db.Observed.ApplyLocalAsync("nested", [new("Top/In/file", new(false, 1, 1, 1))], null, default);
        string[] asked = ["Top", "Top/In", "Top/In/Deep", "Beside", "Scan", "Scan/Here/Deep", "Scans"];
        var waits = db.Pairs.StillToSync("nested", [.. asked.Select(PathNames.Key)]);
        Check.Require(waits.SetEquals(new[] { "Top", "Top/In", "Scan", "Scan/Here/Deep" }.Select(PathNames.Key)), "Folders in each other wait wrongly: " + string.Join(", ", waits));
    }

    private static void Moves()
    {
        static (string Key, string From, string To, bool Copy, bool Tree) Move(string from, string to, bool copy = false, bool tree = true) => (PathNames.Key(from), from, to, copy, tree);
        static string[]? Left(string rule, params (string Key, string From, string To, bool Copy, bool Tree)[] moves) =>
            new PairRules([new(rule)], []).FollowMoves(moves, DateTimeOffset.UnixEpoch)?.Exclusions.Select(e => e.Path).ToArray();

        // One left-out folder got a new name, the ones beside it stayed.
        static long Followed(int folders)
        {
            var names = Enumerable.Range(1, folders).Select(i => "Parent/Out" + i).ToArray();
            var moves = new Counted<(string Key, string From, string To, bool Copy, bool Tree)>([.. names.Select((name, i) => Move(name, i == 0 ? "Parent/New" : name))]);
            var next = new PairRules([.. names.Select(name => new Exclusion(name))], []).FollowMoves(moves, DateTimeOffset.UnixEpoch);
            Check.Require(next?.Exclusions.Select(e => e.Path).SequenceEqual(names.Skip(1).Prepend("Parent/New")) == true, "The rules did not follow the one move");
            return moves.Reads;
        }
        // Once, for the lookup by old name that every rule asks.
        Linear("moves", 1, Followed(Few), Followed(Many));

        const string Rule = "Top/In/Out";
        Check.Require(Left(Rule, Move("Top", "New"), Move("Top/In", "Other")) is ["Other/Out"], "A rule did not follow the deepest move above it");
        Check.Require(Left(Rule, Move("Top", "New"), Move("Top/In", "Top/In")) == null, "A rule left an item that stayed");
        Check.Require(Left(Rule, Move("Top", "New"), Move(Rule, "Copy", copy: true)) is ["New/In/Out", Rule, "Copy"], "A copy did not keep the old rule beside the move above it");
        Check.Require(Left(Rule, Move("Top", "New"), Move(Rule, Rule, copy: true)) is ["New/In/Out", Rule], "The rule did not stay where the other side still has the item");
        Check.Require(Left(Rule, Move(Rule, Rule, copy: true)) == null, "A rule moved although nothing did");

        // A file has nothing below it: its move takes the rule of its own name and passes over one below it, which a folder further up can still take.
        const string Below = "Top/A/private.txt";
        Check.Require(Left(Below, Move("Top/A", "Top/B", tree: false)) == null, "A rule below the name of a file followed the file");
        Check.Require(Left(Below, Move("Top/A", "Copy", copy: true, tree: false), Move("Top", "New")) is ["New/A/private.txt"], "The copy of a file gave its new name a rule, or held the rule at the old name of the folder");
        Check.Require(Left(Below, Move("Top/A", "Top/a", tree: false), Move("Top", "New")) is ["New/A/private.txt"], "The new capitals of a file stopped a rule from following the folder above");
        Check.Require(Left(Below, Move("Top/A", "Top/B", tree: false), Move(Below, "Out/private.txt", tree: false)) is ["Out/private.txt"], "A left-out file did not take its own rule along");
        Check.Require(Left("a", Move("A", "B", tree: false)) is ["B"] && Left("A", Move("A", "B", copy: true, tree: false)) is ["A", "B"], "The rule of a file itself did not follow its move or its copy");
        Check.Require(Left(Rule, Move("Top", "New"), Move("Top/In", "TOP/IN")) == null, "New capitals of a folder did not hold the rule in it");

        // What moved has the time of the move. What stayed, the original of a copy too, keeps its time, and a rule without a time gets none.
        var saved = DateTimeOffset.UnixEpoch; var moved = saved.AddHours(1);
        var range = new FirstSyncRange("Range", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, saved);
        var timed = new PairRules([new("Copied", Kept.Both, saved), new("Stayed", Kept.Both, saved), new("Left", Kept.Both, saved), new("Untimed", Kept.Local)], [], FirstSyncs: [range])
            .FollowMoves([Move("Copied", "Copy", copy: true), Move("Stayed", "Stayed"), Move("Left", "New"), Move("Untimed", "Other"), Move("Range", "Place")], moved)!;
        Check.Require(timed.Exclusions.SequenceEqual([new("Copied", Kept.Both, saved), new("Stayed", Kept.Both, saved), new("New", Kept.Both, moved), new("Other", Kept.Local), new("Copy", Kept.Both, moved)]) &&
            timed.FirstSyncs.SequenceEqual([range with { Path = "Place", Since = moved }]), "The times after the moves are wrong: " + string.Join(", ", timed.Exclusions) + ", " + string.Join(", ", timed.FirstSyncs));
    }

    private static void Linear(string what, int each, long few, long many)
    {
        Console.WriteLine($"Reads of {what}: {Few}={few} {Many}={many}");
        Check.Require(few == Few * each && many == Many * each, $"Not {each} reads for each of the {what}: {Few}={few} {Many}={many}");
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
