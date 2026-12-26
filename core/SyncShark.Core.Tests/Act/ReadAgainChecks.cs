using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

/// <summary>Each try of a file that could not be read looks at the disk again, and stores only what stands there. A file that was never synced and is gone
/// goes with its notice, but not while the folder of the pair is away.</summary>
internal static class ReadAgainChecks
{
    // A device that refuses some files, and lets one change right after its first look.
    private sealed class Refusing(ILocalFiles files, IReadOnlySet<string> refused, Action<string> looked) : TestDoubles.PortableNames(files)
    {
        public override string LocalPath(string path) => PathNames.NormalizeRelative(path);
        public override LocalFacts? Read(PairDef pair, string path)
        {
            if (refused.Contains(path)) throw new UnauthorizedAccessException(path);
            var facts = base.Read(pair, path);
            looked(path);
            return facts;
        }
    }

    public static Task Run() => Check.All([new(nameof(Looks), Looks), new(nameof(RangeSettles), RangeSettles), new(nameof(OtherFile), OtherFile), new(nameof(ReplacedMeanwhile), ReplacedMeanwhile)]);

    private static async Task Looks()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        string Full(string name) => Path.Combine(pair.LocalRoot, name);
        ItemRow Row(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))!;
        foreach (var name in new[] { "again", "changing", "growing", "refused", "synced" }) File.WriteAllText(Full(name), name);
        Directory.CreateDirectory(Full("folder"));
        await db.Observed.ApplyLocalAsync(pair.Id, [new("synced", LocalStat.Read(Full("synced")))], null, default);
        await db.Base.RecordAsync(pair.Id, [new(Row("synced"), RecordKind.Synced, Row("synced").Local, null, null, null, 0)], default);
        File.Delete(Full("synced"));
        string[] names = ["again", "changing", "growing", "refused", "gone", "no folder/gone", "made again", "synced", "folder"];
        await db.Observed.ApplyLocalAsync(pair.Id, [.. names.Select(name => new LocalSeen(name, LocalFacts.Unread(name == "folder")))], null, default);
        var rows = names.Select(Row).ToArray();

        // The observer stores a change of one file between the look at it and the storing of what was seen.
        int changes = 0, made = 0, looks = 0; const int Endless = 100;
        void Looked(string name)
        {
            if (name == "growing" && looks++ < Endless) File.AppendAllText(Full(name), name); // Something writes to it after every look.
            if (name == "made again" && made++ == 0) File.WriteAllText(Full(name), name);
            if (name == "leaving" && Directory.Exists(pair.LocalRoot)) Directory.Move(pair.LocalRoot, pc.At("aside"));
            if (name != "changing" || changes++ != 0) return;
            File.WriteAllText(Full(name), "changed meanwhile");
            db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(Full(name)))], null, default).GetAwaiter().GetResult();
        }
        var provider = new ActorChecks.Provider();
        var actor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base, new Refusing(PcUser.Device(), new HashSet<string> { "refused" }, Looked), provider, provider,
            SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
        var read = await actor.ReadAgainAsync(rows, default);

        Check.Require(read.SetEquals(new[] { "again", "growing", "gone", "no folder/gone", "made again" }.Select(PathNames.Key)), "Read again: " + string.Join(", ", read));
        foreach (var name in new[] { "again", "changing", "made again" })
            Check.Require(Row(name) is { LastError: null } row && row.Local == LocalStat.Read(Full(name)), $"{name}: stored {Row(name).Local}, on the PC {LocalStat.Read(Full(name))}, notice {Row(name).LastError}");
        foreach (var name in new[] { "gone", "no folder/gone" })
            Check.Require(Row(name) is { Local: null, LastError: null }, $"{name}: a file that is gone is still stored as {Row(name).Local}, notice {Row(name).LastError}");
        Check.Require(looks < Endless && Row("growing") is { LastError: null, Local: { Size: > 0 } seen } && seen.Size < new FileInfo(Full("growing")).Length,
            $"A file that keeps changing was read again {looks} times in one turn, or is not stored as it was seen: {Row("growing").Local}, notice {Row("growing").LastError}");
        // A file that is refused, one that was synced and a folder, whose content nobody has listed, keep the unread state and the notice.
        foreach (var name in new[] { "refused", "synced", "folder" })
            Check.Require(Row(name) == rows.Single(row => row.Path == name) && Row(name) is { Local.Size: -1, LastError: nameof(TextKey.FailLocalUnreadable) }, name + " lost its unread state");

        // The folder of the pair goes away right after the look that found nothing, and is away at the next look.
        await db.Observed.ApplyLocalAsync(pair.Id, [new("leaving", LocalFacts.Unread(false))], null, default);
        foreach (var when in new[] { "during the look", "before it" })
        {
            await actor.ReadAgainAsync([Row("leaving")], default);
            Check.Require(!Directory.Exists(pair.LocalRoot) && Row("leaving") is { Local.Size: -1, LastError: nameof(TextKey.FailLocalUnreadable) }, $"The folder of the pair went away {when} and its file counts as gone");
        }
    }

    // An older version stored these files without a number, so no change of the journal tells that they are gone.
    private static async Task RangeSettles()
    {
        await using var f = await Loop.SyncedPair.Synced("kept");
        await f.Range(FirstRunPolicy.NewestWins, OneSidePolicy.CopyOnly);
        await f.Observe(new("gone", LocalFacts.Unread(false)), new("no folder/gone", LocalFacts.Unread(false)));
        await f.Turns();
        await f.RequireSent([], "kept");
        foreach (var name in new[] { "gone", "no folder/gone" }) Check.Require(f.Row(name) == null, $"{name} is still stored, notice {f.Row(name)?.LastError}");
        Check.Require(await f.db.Observed.NextDueAsync(f.pair.Id, default) == null, "A file that is gone is tried again");
        Check.Require(await f.db.Pairs.SettleAsync(f.pair.Id, f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Single(), default), "Files that are gone keep the first sync open");
    }

    // Another file takes the place right after the look, the observer stores it, and from then on the file is refused. It stays as the observer
    // stored it, read or unread, and syncs once it can be opened, without another change.
    private static async Task ReplacedMeanwhile()
    {
        foreach (var readable in new[] { true, false })
        {
            await using var f = await Loop.SyncedPair.Synced();
            const string name = "file", other = "other"; var refused = new HashSet<string>();
            File.WriteAllText(f.At(name), name); File.WriteAllText(f.At(other), "another file");
            var placed = f.Seen(other).Facts!;
            await f.Observe(new LocalSeen(name, LocalFacts.Unread(false, listedId: f.Seen(name).Facts!.FileId)));
            var stored = readable ? placed : LocalFacts.Unread(false, listedId: placed.FileId);
            void Looked(string path)
            {
                if (path != name || !File.Exists(f.At(other))) return;
                File.Move(f.At(other), f.At(name), overwrite: true);
                f.Observe(new LocalSeen(name, stored)).GetAwaiter().GetResult();
                refused.Add(name);
            }
            f.Files = new Refusing(PcUser.Device(), refused, Looked);
            var actor = new Actor(f.pair, () => new(f.pair, DriveType.Fixed), f.db.Observed, f.db.Base, f.Files, f.cloud, f.cloud,
                SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
            foreach (var when in new[] { "at the try in which it came", "at a try that is refused" })
            {
                var read = await actor.ReadAgainAsync([f.Row(name)!], default);
                Check.Require(read.Count == 0 && f.Row(name)?.Local == stored, $"readable {readable}: {when} the file that took the place is stored as {f.Row(name)?.Local}, not {stored}; {read.Count} read");
            }
            refused.Clear();
            await f.Turns();
            await f.RequireSent(["Upload " + name], name);
            Check.Require(f.Row(name) is { LastError: null, Base: not null, Local.Size: >= 0 } row && row.Local.FileId == placed.FileId, $"readable {readable}: the file that took the place did not sync: {f.Row(name)?.Local}, notice {f.Row(name)?.LastError}");
        }
    }

    // A left-out file that was never synced is moved onto the place of an unread one, and the observer has not told of it yet: its exclusion is still at
    // its old name. A file that has the number of its row is taken at once.
    private static async Task OtherFile()
    {
        await using var f = await Loop.SyncedPair.Synced("kept");
        await f.Exclude("left");
        foreach (var name in new[] { "left", "place", "own" }) File.WriteAllText(f.At(name), name);
        LocalSeen Unread(string name) => new(name, LocalFacts.Unread(false, listedId: f.Seen(name).Facts!.FileId));
        var place = Unread("place");
        await f.Observe(f.Seen("left"), place, Unread("own"));
        File.Move(f.At("left"), f.At("place"), overwrite: true);
        await f.Turns();
        await f.RequireSent(["Upload own"], "kept");
        Check.Require(f.Row("place") is { Local: { Size: -1, FileId: var number }, LastError: nameof(TextKey.FailLocalUnreadable) } && number == place.Facts!.FileId, $"The row took another file: {f.Row("place")?.Local}, notice {f.Row("place")?.LastError}");
        // Now the observer tells of the move.
        await f.Observe(new("left", null), f.Seen("place"));
        await f.Turns();
        await f.RequireSent([], "kept", "own");
        Check.Require(Loop.OldNameOfLeftOutCheck.Rules(f) is ["place"] && f.Row("place") is { Local.Size: > 0, LastError: null }, $"Left out are {string.Join(", ", Loop.OldNameOfLeftOutCheck.Rules(f))}, stored is {f.Row("place")?.Local}, notice {f.Row("place")?.LastError}");
    }
}
