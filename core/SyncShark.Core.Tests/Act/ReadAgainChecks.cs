using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

/// <summary>Each try of a file that could not be read looks at the disk again, and stores only what stands there.</summary>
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

    public static async Task Run()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        string Full(string name) => Path.Combine(pair.LocalRoot, name);
        ItemRow Row(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))!;
        foreach (var name in new[] { "again", "changing", "refused" }) File.WriteAllText(Full(name), name);
        Directory.CreateDirectory(Full("folder"));
        string[] names = ["again", "changing", "refused", "gone", "folder"];
        await db.Observed.ApplyLocalAsync(pair.Id, [.. names.Select(name => new LocalSeen(name, LocalFacts.Unread(name == "folder")))], null, default);
        var rows = names.Select(Row).ToArray();

        // The observer stores a change that comes between the look at the file and the storing of what was seen.
        var changes = 0;
        void Looked(string name)
        {
            if (name != "changing" || changes++ != 0) return;
            File.WriteAllText(Full(name), "changed meanwhile");
            db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(Full(name)))], null, default).GetAwaiter().GetResult();
        }
        var provider = new ActorChecks.Provider();
        var actor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base, new Refusing(PcUser.Device(), new HashSet<string> { "refused" }, Looked), provider, provider,
            SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
        var read = await actor.ReadAgainAsync(rows, default);

        Check.Require(read.SetEquals(new[] { "again", "changing" }.Select(PathNames.Key)), "Read again: " + string.Join(", ", read));
        foreach (var name in new[] { "again", "changing" })
            Check.Require(Row(name) is { LastError: null } row && row.Local == LocalStat.Read(Full(name)), $"{name}: stored {Row(name).Local}, on the PC {LocalStat.Read(Full(name))}, notice {Row(name).LastError}");
        // A file that is refused or gone and a folder, whose content nobody has listed, keep the unread state and the notice.
        foreach (var name in new[] { "refused", "gone", "folder" })
            Check.Require(Row(name) == rows.Single(row => row.Path == name) && Row(name) is { Local.Size: -1, LastError: nameof(TextKey.FailLocalUnreadable) }, name + " lost its unread state");
    }
}
