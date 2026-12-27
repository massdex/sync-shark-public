namespace SyncShark.Core.Tests.Store;

/// <summary>What is left out shows no notice that it cannot be read or was skipped, and does not count; a removal that Dropbox or the PC refused still
/// shows. Once it syncs again and still cannot be read, it has its ordinary notice. A page and a scan store the same.</summary>
internal static class LeftOutNoticeChecks
{
    private const string A = "A", B = "B", Pair = "p";
    private const long Number = 7, Other = 9;
    private const string Unreadable = nameof(TextKey.FailLocalUnreadable), Skipped = nameof(TextKey.FailSkipped), Refused = nameof(TextKey.FailRemovalLeftItems);

    public static Task Run() => Check.All([
        .. from scan in new[] { false, true } from folder in new[] { false, true } from skipped in new[] { false, true }
           select new Check($"{nameof(OnPc)} {Name(scan, folder)}{(skipped ? " skipped" : "")}", () => OnPc(scan, folder, skipped)),
        .. from scan in new[] { false, true } from folder in new[] { false, true } from check in new Func<bool, bool, Task>[] { InDropbox, OldText, OldNameTaken }
           select new Check($"{check.Method.Name} {Name(scan, folder)}", () => check(scan, folder)),
        new(nameof(NewNameFirst), NewNameFirst)]);

    private static string Name(bool scan, bool folder) => $"{(scan ? "scan" : "page")} {(folder ? "folder" : "file")}";

    private static async Task With(string[] leftOut, Func<Db, Task> check)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            await using var db = await Db.OpenAsync(Path.Combine(temp.FullName, "notices.db"), default);
            await db.Pairs.AddAsync(new(Pair, "Pair A", temp.FullName, "", "dropbox", "account", new([.. leftOut.Select(name => new Exclusion(name))], []), null, null), default);
            await check(db);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
    }

    private static Task LeaveOut(Db db, params string[] names) => db.Pairs.SetRulesAsync(Pair, r => r with { Exclusions = [.. names.Select(name => new Exclusion(name))] }, default);
    private static LocalFacts There(bool folder) => new(folder, Number, folder ? 0 : 3, folder ? 0 : 5);
    private static LocalFacts Unread(bool folder, bool skipped, long number = Number) => LocalFacts.Unread(folder, skipped ? TextKey.SkipLink : null, number);

    private static async Task Observe(Db db, bool scan, params LocalSeen[] seen)
    {
        if (!scan) { await db.Observed.ApplyLocalAsync(Pair, seen, null, default); return; }
        await using var session = await db.Observed.OpenRepairAsync(Pair, false, null, default);
        await session.AddLocalAsync(seen, default); await session.MergeAsync(true, false, default);
    }

    private static async Task ObserveDropbox(Db db, bool scan, RemoteSeen seen)
    {
        if (!scan) { await db.Observed.ApplyRemoteAsync(Pair, [seen], null, default); return; }
        await using var session = await db.Observed.OpenRepairAsync(Pair, false, null, default);
        await session.AddRemoteAsync([seen], default); await session.MergeAsync(false, true, default);
    }

    // Exactly these notices are listed and counted.
    private static async Task Shows(Db db, string when, params (string Path, string Reason)[] expected)
    {
        var shown = await db.Notices.NoticesAsync(Pair, default).Select(n => (Path: n.Path!, Reason: n.Error)).ToArrayAsync();
        var counted = (await db.Notices.NoticeCountsAsync(Pair, false, default))!.Values.Sum();
        Check.Require(shown.Order().SequenceEqual(expected.Order()) && counted == expected.Length, $"{when}: {counted} counted, shown are {string.Join(", ", shown)} instead of {string.Join(", ", expected)}");
    }

    private static Task OnPc(bool scan, bool folder, bool skipped) => With([A], async db =>
    {
        await Observe(db, scan, new LocalSeen(A, Unread(folder, skipped)));
        Check.Require(db.Pairs.Find(Pair, PathNames.Key(A))?.Local is { Size: -1 }, "The left-out item was not stored as unread");
        await Shows(db, "Left out and unread");
        // The removal of its copy was refused.
        var removal = new PendingRemoval(A, Side.Local, "7");
        await db.Pairs.SetRulesAsync(Pair, r => r with { Removals = [removal] }, default);
        await db.Pairs.FinishRemovalAsync(Pair, removal, Refused, default);
        foreach (var facts in new[] { There(folder), Unread(folder, skipped), There(folder) })
        {
            await Observe(db, scan, new LocalSeen(A, facts));
            await Shows(db, $"A refused removal, then the item has the size {facts.Size}", (A, Refused));
        }
        await db.Write(c => c.Exec(SqlKey.ClearNotice, ("p", Pair), ("k", PathNames.Key(A))), default);
        await Observe(db, scan, new LocalSeen(A, Unread(folder, skipped)));
        await LeaveOut(db);
        await Observe(db, scan, new LocalSeen(A, Unread(folder, skipped)));
        await Shows(db, "It syncs again and is unread", (A, skipped ? Skipped : Unreadable));
    });

    private static Task InDropbox(bool scan, bool folder) => With([A], async db =>
    {
        var unread = new RemoteSeen(A, new(folder, "id", null, null, -1, 0));
        await ObserveDropbox(db, scan, unread);
        await Shows(db, "Left out and unread in Dropbox");
        await LeaveOut(db);
        await ObserveDropbox(db, scan, unread);
        await Shows(db, "It syncs again and is unread in Dropbox", (A, nameof(TextKey.FailRemoteUnreadable)));
        await LeaveOut(db, A);
        await ObserveDropbox(db, scan, unread);
        await Shows(db, "Left out again, nothing else changed");
    });

    // The text was stored before, by an older version for example, and the item is seen again as it was.
    private static Task OldText(bool scan, bool folder) => With([], async db =>
    {
        await Observe(db, scan, new LocalSeen(A, Unread(folder, false)));
        await Shows(db, "Unread", (A, Unreadable));
        await LeaveOut(db, A);
        await Observe(db, scan, new LocalSeen(A, Unread(folder, false)));
        await Shows(db, "Left out, nothing else changed");
    });

    // In one write the left-out item gets a new name and something else that is skipped takes the old one. Neither can be read.
    private static Task OldNameTaken(bool scan, bool folder) => With([A], async db =>
    {
        await Observe(db, scan, new LocalSeen(A, There(folder)));
        await Observe(db, scan, new(A, Unread(folder, true, Other)), new(B, Unread(folder, false)));
        var rules = db.Pairs.Find(Pair)!.Rules.Exclusions.Select(e => e.Path).Order().ToArray();
        Check.Require(folder ? rules is [B] : rules is [A, B], "Left out: " + string.Join(", ", rules));
        if (folder) await Shows(db, "The old name is no longer left out", (A, Skipped));
        else await Shows(db, "Both files stay left out");
    });

    // The new name was stored with its notice while the item still had the old one too.
    private static Task NewNameFirst() => With([A], async db =>
    {
        await Observe(db, false, new LocalSeen(A, There(false)));
        await Observe(db, false, new LocalSeen(B, Unread(false, false)));
        await Shows(db, "Both names are there", (B, Unreadable));
        await Observe(db, false, new LocalSeen(A, null));
        Check.Require(db.Pairs.Find(Pair)!.Rules.Exclusions.Select(e => e.Path).SequenceEqual([B]), "The exclusion did not go with the item");
        await Shows(db, "The exclusion came to a name that had its notice");
    });
}
