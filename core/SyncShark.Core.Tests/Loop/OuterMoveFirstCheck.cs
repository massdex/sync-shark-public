using System.Reflection;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A synced folder is renamed and another synced item is moved into it, both known in one turn: the folder is moved whole by one request and
/// then the item, whichever of their old names comes first.</summary>
internal static class OuterMoveFirstCheck
{
    // The synced files and the moves in their order.
    private static readonly (string Name, string[] Synced, (string From, string To)[] Moves)[] Others =
    [
        ("Chain", ["A/a", "B/b"], [("B", "C"), ("A", "B")]),
        ("Circle", ["A/a", "B/b"], [("A", "aside"), ("B", "A"), ("aside", "B")]),
        ("ChainIntoRenamed", ["A/a", "B/b", "K/k"], [("K", "N"), ("B", "N/B"), ("A", "B")]),
        ("CircleIntoRenamed", ["A/a", "K/k"], [("K", "N"), ("A", "K"), ("K", "N/A")]),
        ("Nested", ["A/a", "B/b", "K/k"], [("K", "N"), ("B", "N/B"), ("A", "N/B/A")]),
        ("MovedOut", ["K/k", "K/x"], [("K/x", "Z"), ("K", "N")]),
        ("MovedOutBefore", ["K/k", "K/x"], [("K/x", "B"), ("K", "N")]),
    ];

    public static Task Run() => Check.All([
        .. from item in new[] { "A", "Z" } from folder in new[] { true, false } from side in new[] { Side.Local, Side.Remote } from files in new[] { 3, 50, 500 }
           where files == 3 || item == "A" && folder && side == Side.Local
           select new Check($"{nameof(IntoRenamed)} {item} {(folder ? "folder" : "file")} moved on {side}, {files} files", () => IntoRenamed(item, folder, side, files)),
        .. from other in Others from side in new[] { Side.Local, Side.Remote } select new Check($"{other.Name} moved on {side}", () => Settled(other.Synced, other.Moves, side)),
        new(nameof(BothSides), BothSides), new(nameof(RefusedFolder), RefusedFolder)]);

    /// <summary>The account; it names each item of each request it gets.</summary>
    public class Counted : DispatchProxy
    {
        internal IRemoteWriter Cloud = null!;
        internal readonly List<string> Requests = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (args![0] is IEnumerable<MoveItem> moves) Requests.AddRange(moves.Select(m => "Move " + m.ToPath));
            else if (args[0] is System.Collections.IEnumerable items) foreach (var _ in items) Requests.Add(method!.Name);
            return method!.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }

    internal static List<string> Count(SyncedPair f)
    {
        f.Writer = DispatchProxy.Create<IRemoteWriter, Counted>();
        var counted = (Counted)(object)f.Writer; counted.Cloud = f.cloud;
        return counted.Requests;
    }

    private static Task Moved(SyncedPair f, Side side, params (string From, string To)[] moves)
    {
        if (side == Side.Local) return f.Journal(observed => observed(), () => { foreach (var (from, to) in moves) Directory.Move(f.At(from), f.At(to)); });
        foreach (var (from, to) in moves) f.cloud.User.Move("/Parent/" + from, "/Parent/" + to);
        return f.ObserveDropbox();
    }

    // The files of the pair with their numbers on the PC and in Dropbox.
    private static async Task<Dictionary<string, (long Pc, string? Dropbox)>> Now(SyncedPair f)
    {
        var files = new Dictionary<string, (long, string?)>();
        foreach (var full in Directory.EnumerateFiles(f.pair.LocalRoot, "*", SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(f.pair.LocalRoot, full).Replace('\\', '/');
            files.Add(path, (LocalStat.Read(full)!.FileId, (await f.InDropbox(path))?.Id));
        }
        return files;
    }

    private static async Task IntoRenamed(string item, bool folder, Side side, int count)
    {
        string[] inside = folder ? ["/a"] : [""], files = [.. Enumerable.Range(0, count).Select(i => "/" + i)];
        await using var f = await SyncedPair.Synced([.. files.Select(x => "K" + x), .. inside.Select(x => item + x)]);
        var before = await Now(f); var requests = Count(f);
        await Moved(f, side, ("K", "N"), (item, "N/" + item));
        await f.Turns(); await MovedAcrossPagesCheck.Retried(f);
        var sent = f.sent.ToArray(); var after = await Now(f);
        var story = $"{requests.Count} requests to Dropbox, done {sent.Length}: {string.Join(", ", sent.Take(8))}";
        Console.WriteLine($"A folder with {count} files renamed on {side} and {(folder ? "a folder" : "a file")} {item} moved into it: {story}");
        Check.Require(after.Count == before.Count && files.All(x => after["N" + x] == before["K" + x]) && inside.All(x => after[$"N/{item}{x}"] == before[item + x]), "A file is not at its new name on both sides, or is another one. " + story);
        var move = side == Side.Local ? nameof(Op.MoveRemote) : nameof(Op.MoveLocal);
        Check.Require(sent.SequenceEqual([move + " N", $"{move} N/{item}"]), "The folder was not moved whole before the item. " + story);
        Check.Require(side == Side.Remote ? requests.Count == 0 : requests.SequenceEqual(["Move /Parent/N", "Move /Parent/N/" + item]), "Dropbox got other requests: " + string.Join(", ", requests.Take(8)));
    }

    private static async Task Settled(string[] synced, (string From, string To)[] moves, Side side)
    {
        await using var f = await SyncedPair.Synced(Content, synced);
        await Moved(f, side, moves);
        await f.Turns(); await MovedAcrossPagesCheck.Retried(f);
        RequireMoved(f, synced, moves);
    }

    // Each file holds its first name, so another file's content under its name is noticed.
    private static byte[] Content(string path) => System.Text.Encoding.UTF8.GetBytes(path);

    // Both sides hold what the moves, one after the other, make of the synced files and their folders, and nothing else.
    private static void RequireMoved(SyncedPair f, string[] synced, (string From, string To)[] moves)
    {
        var story = "Done: " + string.Join(", ", f.sent);
        Console.WriteLine(story);
        string Place(string path) => moves.Aggregate(path, (at, move) => PathNames.IsSelfOrUnderKey(at, move.From) ? move.To + at[move.From.Length..] : at);
        TreeEntry[] expected = [.. synced.SelectMany(PathNames.Ancestors).Distinct().Select(folder => new TreeEntry(Place(folder), null)), .. synced.Select(file => new TreeEntry(Place(file), Content(file)))];
        TreeCompare.Equal(expected, Convergence.PcUser.Local(f.pair.LocalRoot), "PC. " + story);
        TreeCompare.Equal(expected, TreeCompare.Remote(f.cloud, f.pair.RemoteRoot).Tree, "Dropbox. " + story);
        Check.Require(!f.sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal) && File.Exists(f.At(s.Split(' ', 2)[1]))), "A file that is there was deleted. " + story);
    }

    // K is renamed on the PC and A is moved into the folder N that was made in Dropbox at the same time.
    private static async Task BothSides()
    {
        string[] synced = ["K/k", "A/a"];
        await using var f = await SyncedPair.Synced(Content, synced);
        await Moved(f, Side.Local, ("K", "N"));
        f.cloud.User.CreateFolder("/Parent/N");
        await Moved(f, Side.Remote, ("A", "N/A"));
        await f.Turns(); await MovedAcrossPagesCheck.Retried(f);
        RequireMoved(f, synced, [("K", "N"), ("A", "N/A")]);
    }

    // Dropbox refuses the folder's move once: the item does not wait for its next try and is never deleted.
    private static async Task RefusedFolder()
    {
        string[] synced = ["K/k", "A/a"]; (string From, string To)[] moves = [("K", "N"), ("A", "N/A")];
        await using var f = await SyncedPair.Synced(Content, synced);
        var id = (await f.InDropbox("A/a"))!.Id;
        f.cloud.Faults.Add(new(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.TooManyFiles));
        await Moved(f, Side.Local, moves);
        await f.Turns();
        Check.Require((await f.InDropbox("N/A/a"))?.Id == id, "The item waited for the folder. Done: " + string.Join(", ", f.sent));
        await MovedAcrossPagesCheck.Retried(f);
        RequireMoved(f, synced, moves);
    }
}
