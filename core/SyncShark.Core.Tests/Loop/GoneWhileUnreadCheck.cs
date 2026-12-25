using System.Security.AccessControl;
using SyncShark.Core.Store;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Something is deleted or moved in a synced folder while the app is closed and the folder cannot be read, and a Repair runs meanwhile. Once the
/// folder has been listed whole again, what is missing in it counts as gone; until then nothing does.</summary>
internal static class GoneWhileUnreadCheck
{
    private const uint List = (uint)FileSystemRights.ListDirectory;

    public static Task Run() => Check.All([new(nameof(Listed), Listed), new(nameof(StillRefused), StillRefused), new(nameof(Cost), Cost), new(nameof(Plans), Plans)]);

    // One file is deleted, one moved to another folder, one is still there; a subfolder stays unread, and what was deleted in it is not known.
    private static async Task Listed()
    {
        await using var f = await SyncedPair.Synced("A/left", "A/gone", "A/moved", "A/Sub/gone", "B/");
        var moved = (await f.InDropbox("A/moved"))!;
        System.IO.File.Delete(f.At("A/Sub/gone"));
        await f.Denied("A/Sub", List, async () =>
        {
            await f.Denied("A", List, async () =>
            {
                System.IO.File.Delete(f.At("A/gone")); System.IO.File.Move(f.At("A/moved"), f.At("B/moved"));
                await UnreadIdentityCheck.Listed(f);
                Check.Require(f.Row("A")!.Local is { Size: -1 } && f.Row("A/gone")!.Local != null, "The refused folder was not stored as unread, or lost a file");
            });
            await Changed(f, "A");
        });
        await f.RequireSent(["DeleteRemote A/gone", "MoveRemote B/moved"], "A/left", "A/Sub/gone", "B/moved");
        Check.Require((await f.InDropbox("B/moved"))!.Id == moved.Id, "The moved file lost its history in Dropbox");
    }

    // The folder changes but still cannot be listed: nothing in it counts as deleted.
    private static async Task StillRefused()
    {
        await using var f = await SyncedPair.Synced("A/left", "A/gone");
        await f.Denied("A", List, async () =>
        {
            System.IO.File.Delete(f.At("A/gone"));
            await UnreadIdentityCheck.Listed(f);
            await Changed(f, "A");
        });
        await f.RequireSent([], "A/left", "A/gone");
    }

    // The folder's next change is recorded and the turns run.
    private static Task Changed(SyncedPair f, string folder) => f.Journal(async observed =>
    {
        System.IO.File.SetAttributes(f.At(folder), FileAttributes.Directory | FileAttributes.NotContentIndexed);
        await observed(); await f.Turns();
    });

    // The statements of one listing: a fixed number, and as many for each file whatever the size of the folder.
    private static async Task Cost()
    {
        var counted = new List<(int Files, int Statements)>();
        foreach (var files in new[] { 50, 500 })
        {
            var statements = 0;
            await TraceOpened(_ => Interlocked.Increment(ref statements), async () =>
            {
                await using var f = await SyncedPair.Synced([.. Enumerable.Range(0, files).Select(i => "A/" + i)]);
                await f.Observe(new LocalSeen("A", LocalFacts.Unread(true, listedId: f.Row("A")!.Local!.FileId)));
                await f.Journal(async observed =>
                {
                    Interlocked.Exchange(ref statements, 0);
                    System.IO.File.SetAttributes(f.At("A"), FileAttributes.Directory | FileAttributes.NotContentIndexed);
                    await observed();
                });
                counted.Add((files, Volatile.Read(ref statements)));
                Check.Require(f.Row("A")!.Local is { Size: >= 0 }, "The folder was not listed");
            });
        }
        Console.WriteLine("Listed again: " + string.Join(", ", counted.Select(c => $"{c.Files} files {c.Statements} statements")));
        var perFile = (counted[1].Statements - counted[0].Statements) / (double)(counted[1].Files - counted[0].Files);
        Check.Require(perFile <= 1.1, $"A listed file costs {perFile} statements");
    }

    // The statements of a turn and of a listed folder find their rows by an index.
    private static async Task Plans()
    {
        await using var f = await SyncedPair.Synced("A/left");
        using var c = f.db.Connect(); c.DueAt = 0; ObservedStore.Scope(c, f.pair.Id); c.Exec(SqlKey.CreateTemp);
        foreach (var key in new[] { SqlKey.Due, SqlKey.NextDue, SqlKey.MissingLocal })
        {
            using var plan = c.Cmd(key, ("p", f.pair.Id), ("k", PathNames.Key("A")), ("now", 0), ("limit", 1), ("after", 0));
            ObservedStore.BindUnreadKeys(plan, Side.Local);
            plan.CommandText = "EXPLAIN QUERY PLAN " + plan.CommandText;
            using var r = plan.ExecuteReader();
            var steps = new List<string>();
            while (r.Read()) steps.Add(r.GetString(3));
            Check.Require(steps.Any(s => s.StartsWith("SEARCH item USING", StringComparison.Ordinal)) && !steps.Any(s => s.StartsWith("SCAN item", StringComparison.Ordinal)), key + " reads the whole table: " + string.Join("; ", steps));
        }
    }
}
