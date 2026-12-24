using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A move that is refused or has to wait holds its old and its new name until one shared deadline.</summary>
internal sealed class RefusedMoveCheck : IAsyncDisposable
{
    private const string Refusal = nameof(TextKey.FailDropboxNoPermission);
    private const int TurnLimit = 4;
    private static readonly LocalFacts Local = new(false, 7, 1, TimeSpan.TicksPerDay);
    private static readonly RemoteFacts Remote = new(false, "id", "rev", "hash", 1, 1);
    private readonly FakeTimeProvider clock = new();
    private readonly CancellationTokenSource stop = new();
    private Func<PairDef, PathScope> scope = null!;
    private RemoteFeed.RemoteFeed feed = null!;
    private Task running = Task.CompletedTask;
    private int uploads;
    private FakeDropbox account = null!;
    private PcUser Pc { get; } = new();
    private Act.ActorChecks.Provider Cloud { get; } = new();
    private PairDef Pair { get; set; } = null!;
    private Db Db { get; set; } = null!;
    private int Relists { get; set; }
    private int LocalFailures { get; set; }

    public static async Task Run()
    {
        var failures = new List<Exception>();
        foreach (var check in new Func<Task>[] { Refused, Waits, Unsent, Changed, Lost, Split, UnequalDeadlines, Retry, LaterChange, SeenLater, RenamedAgain, SecondLink, UnreadLink, Restart, LocalRefusal, Folder, SourceChange, ArrivalRetry, ArrivalWait, ArrivalNotice, SourceEnds, FolderEnds, SkippedSource, FailedSource, FolderArrival, RefusedAfterChange, TakenName, SecondNameWait, RetryCost, HeldCost })
            try { await check(); }
            catch (Exception e) { failures.Add(new InvalidDataException(check.Method.Name, e)); }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    private static async Task Refused()
    {
        await using var f = await Renamed();
        await f.Turns();
        Console.WriteLine($"Refused rename: {f.Cloud.Moves.Count} requests in {TurnLimit} turns at one time");
        await f.RequireHeld(1, Refusal);
        for (var sent = 2; sent <= 4; sent++)
        {
            await f.ToDeadline(); await f.Turns();
            await f.RequireHeld(sent, Refusal);
        }
    }

    // A provider wait is kept to the millisecond and raises no notice.
    private static async Task Waits()
    {
        await using var f = await Renamed();
        var wait = TimeSpan.FromSeconds(7);
        f.Cloud.Move = _ => new(Outcome.Transient, null, nameof(TextKey.WaitTooManyRequests), wait);
        var due = f.Db.NowMs + (long)wait.TotalMilliseconds;
        await f.Turns();
        await f.RequireHeld(1, null);
        Check.Require((await f.Deadlines())["OLD"] == due, "The provider's wait was not the pair's deadline");
    }

    // The effect gate holds a move before it is sent; both names wait then too.
    private static async Task Unsent()
    {
        await using var f = await Renamed(p => new(p with { Rules = p.Rules with { Exclusions = [new("new", Kept.Both)] } }));
        await f.Turns();
        await f.RequireHeld(0, null);
    }

    private static async Task Changed()
    {
        await using var f = await Renamed();
        f.Cloud.Move = _ => new(Outcome.Changed, null, null, null);
        await f.Turns();
        await f.RequireHeld(1, null);
    }

    // An uncertain move asks for a new observation and holds neither name, also when the new name was still waiting.
    private static async Task Lost()
    {
        await using var f = await Renamed();
        await f.Turns(); await f.Db.Pairs.RetryAsync(f.Pair.Id, "old", default);
        f.Cloud.Move = _ => new(Outcome.Lost, null, null, null);
        await f.Turns(1);
        Check.Require(f.Relists == 1 && f.Cloud.Moves.Count == 2 && f.Due("OLD") && f.Due("NEW"), "An uncertain move did not go back to observation as one pair");
    }

    private static async Task Split()
    {
        await using var f = await Renamed();
        await f.Turns(); await f.Db.Pairs.RetryAsync(f.Pair.Id, "old", default);
        f.Cloud.Move = _ => new(Outcome.Permanent, null, nameof(TextKey.FailDropboxTooManyFiles), null);
        await f.Turns(1);
        Check.Require(f.Due("OLD") && f.Due("NEW") && f.Read().Moves.Count == 0, "A split move left one name waiting for the pair's old deadline");
    }

    // The old name comes due first: its waiting new name still makes it a move, never a deletion.
    private static async Task UnequalDeadlines()
    {
        await using var f = await Renamed();
        await f.Turns();
        var arrival = f.Row("new")!; var due = (await f.Deadlines())["OLD"];
        await f.Db.Base.RecordAsync(f.Pair.Id, [new(arrival, RecordKind.Waiting, arrival.Local, null, null, null, due + 60_000)], default);
        await f.ToDeadline(); await f.Turns();
        await f.RequireHeld(2, Refusal);
    }

    private static async Task Retry()
    {
        await using var f = await Renamed();
        await f.Turns();
        Check.Require((await f.Db.Pairs.RetryAsync(f.Pair.Id, "old", default)).Found, "The refused rename offered no Retry");
        await f.Turns();
        await f.RequireHeld(2, Refusal);
        await f.Db.Pairs.RetryAsync(f.Pair.Id, "old", default);
        f.Cloud.Move = _ => new(Outcome.Done, Remote with { Rev = "moved" }, null, null);
        await f.Turns(1);
        Check.Require(f.Cloud.Moves.Count == 3 && f.Row("old") == null && f.Row("new") is { Base: not null, LastError: null }, "An accepted Retry did not finish the rename");
    }

    // The file is saved again under its new name, before the request and while it is out: that change waits with the refused rename.
    private static async Task LaterChange()
    {
        await using var f = await Renamed();
        await f.Turns();
        var edited = Local with { MtimeTicks = Local.MtimeTicks + TimeSpan.TicksPerSecond };
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("new", edited)], null, default);
        await f.Turns();
        await f.RequireHeld(1, Refusal);

        f.Cloud.Move = _ => {
            f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("new", edited with { MtimeTicks = edited.MtimeTicks + TimeSpan.TicksPerSecond })], null, default).GetAwaiter().GetResult();
            return new(Outcome.Permanent, null, Refusal, null);
        };
        await f.ToDeadline(); await f.Turns();
        await f.RequireHeld(2, Refusal);

        await using var source = await Renamed();
        await source.Turns();
        await source.Db.Observed.ApplyRemoteAsync(source.Pair.Id, [new("old", Remote with { Rev = "edited", Hash = "edited" })], null, default);
        Check.Require(source.Due("OLD"), "An edit of the old name waited for the refused move's deadline");
    }

    // Dropbox made the move after all and its feed says so: neither name waits for the deadline.
    private static async Task SeenLater()
    {
        await using var f = await Renamed();
        await f.Turns();
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("new", Remote)], null, default);
        Check.Require(f.Due("NEW"), "A move seen in Dropbox still held its new name");
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("old", null)], null, default);
        Check.Require(f.Due("OLD") && f.Due("NEW"), "A move seen in Dropbox still held a name");
    }

    // A waiting file is renamed once more: the last name waits too, and the move at the deadline goes there.
    private static async Task RenamedAgain()
    {
        await using var f = await Renamed();
        await f.Turns();
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("new", null), new("last", Local)], null, default);
        await f.Turns();
        Check.Require(f.Cloud.Moves.Count == 1 && f.uploads == 0 && f.Cloud.Deletes.Count == 0 && !f.Due("LAST"), "Another rename sent the refused move at once");
        await f.ToDeadline(); await f.Turns(1);
        Check.Require(f.Cloud.Moves.Count == 2 && f.Cloud.Moves[^1].ToPath.EndsWith("/last", StringComparison.Ordinal), "The deadline did not send the move to the last name");
    }

    // A second name of the same PC file leaves no single move, so nothing waits for one.
    private static async Task SecondLink()
    {
        await using var f = await Renamed();
        await f.Turns();
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("link", Local)], null, default);
        Check.Require(f.Due("NEW") && f.Due("LINK"), "A name waited for a move that no longer has one target");
    }

    // A second name that cannot be read is no target of the move, so both names go on waiting.
    private static async Task UnreadLink()
    {
        await using var f = await Renamed();
        await f.Turns();
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("link", LocalFacts.Unread(false, listedId: Local.FileId))], null, default);
        Check.Require(!f.Due("OLD") && !f.Due("NEW"), "An unread second name ended the wait of the refused move");
    }

    // Unrelated items come due behind many waiting renames, in several batches, or none does: the turn's work is the same as beside one.
    private static async Task HeldCost()
    {
        const int Batch = 10, Batches = 3;
        var work = new List<(int Statements, int Steps)[]>();
        foreach (var held in new[] { 1, 1_000 })
        {
            await using var f = await Renamed();
            var moves = Enumerable.Range(0, held).Select(i => (Key: "M" + i, Local: Local with { FileId = 100 + i }, Remote: Remote with { Id = "m" + i })).ToArray();
            await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [.. moves.Select(m => new LocalSeen(m.Key, m.Local))], null, default);
            await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [.. moves.Select(m => new RemoteSeen(m.Key, m.Remote))], null, default);
            await f.Db.Base.RecordAsync(f.Pair.Id, [.. moves.Select(m => new Recorded(f.Row(m.Key)!, RecordKind.Synced, m.Local, m.Remote, null, null, 0))], default);
            await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [.. moves.SelectMany(m => new LocalSeen[] { new(m.Key, null), new("to-" + m.Key, m.Local) })], null, default);
            await f.Turns();
            var turns = new List<(int, int)> { f.Work(int.MaxValue, out var none) };
            Check.Require(f.Cloud.Moves.Count == held + 1 && none.Count == 0, $"{held} refused renames did not all wait");
            // Their names sort behind the waiting ones.
            await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [.. Enumerable.Range(0, Batch * Batches).Select(i => new LocalSeen("z" + i, Local with { FileId = 10_000 + i }))], null, default);
            for (var i = 0; i < Batches; i++)
            {
                turns.Add(f.Work(Batch, out var rows));
                Check.Require(rows.Count == Batch && rows.All(r => r.Key[0] == 'Z'), "A batch did not hold the due items");
                await f.Db.Base.RecordAsync(f.Pair.Id, [.. rows.Select(r => new Recorded(r, RecordKind.Waiting, r.Local, null, null, null, f.Db.NowMs + 600_000))], default);
            }
            Console.WriteLine($"Turns with {held} waiting renames, none due and then {Batches} batches of {Batch}: (statements, VM steps) {string.Join(" ", turns)}");
            work.Add([.. turns]);
        }
        Check.Require(work[0].All(t => t.Steps > 0) && work[0].SequenceEqual(work[1]), "The work of a turn grew with its waiting renames");
    }
    private delegate int Progress(nint context);
    [System.Runtime.InteropServices.DllImport("e_sqlite3")] private static extern void sqlite3_progress_handler(nint db, int steps, Progress count, nint context);
    /// <summary>Reads one batch and counts its statements and the steps inside them.</summary>
    private (int Statements, int Steps) Work(int limit, out IReadOnlyList<ItemRow> rows)
    {
        int statements = 0, steps = 0;
        Statement statement = (_, _) => statements++;
        Progress step = _ => { steps++; return 0; };
        OpenHook trace = (db, _, _) => { sqlite3_trace(db, statement, 0); sqlite3_progress_handler(db, 1, step, 0); return 0; };
        Check.Require(sqlite3_auto_extension(trace) == 0, "Could not trace the turn");
        try { rows = Read(limit).Rows; }
        finally { sqlite3_cancel_auto_extension(trace); }
        return (statements, steps);
    }

    // One Retry of several notices reads the pair's rules once, and not at all for an item that has no identity to match.
    private static async Task RetryCost()
    {
        foreach (var (names, identified, reads) in new[] { (1, true, 1), (3, true, 1), (3, false, 0) })
        {
            await using var f = await Renamed();
            await f.Turns(); await f.Db.Pairs.IgnoreAsync(f.Pair.Id, "old", default);
            await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [.. Enumerable.Range(0, names).Select(i => new LocalSeen("a" + i, identified ? Local with { FileId = 200 + i } : LocalFacts.Unread(false, TextKey.SkipLink)))], null, default);
            if (identified) await f.Db.Base.RecordAsync(f.Pair.Id, [.. Enumerable.Range(0, names).Select(i => f.Row("a" + i)!).Select(r => new Recorded(r, RecordKind.Failed, r.Local, null, null, Refusal, f.Db.NowMs + 60_000))], default);
            var notices = new List<Notice>();
            await foreach (var n in f.Db.Pairs.NoticesAsync(f.Pair.Id, default)) notices.Add(n);
            Check.Require(notices.Count == names, $"The fixture has {notices.Count} notices instead of {names}");
            var read = 0;
            Statement count = (_, sql) => { if (sql.Contains(" FROM pair WHERE id=", StringComparison.Ordinal)) read++; };
            OpenHook trace = (db, _, _) => { sqlite3_trace(db, count, 0); return 0; };
            Check.Require(sqlite3_auto_extension(trace) == 0, "Could not trace the Retry");
            bool[] done;
            try { done = await f.Db.Pairs.ApplyNoticesAsync(f.Pair.Id, notices, null, false, default); }
            finally { sqlite3_cancel_auto_extension(trace); }
            Check.Require(done.All(d => d) && read == reads, $"A Retry of {names} notices read the pair {read} times instead of {reads}");
        }
    }

    private static async Task Restart()
    {
        await using var f = await Renamed();
        await f.Turns();
        await f.Reopen(); await f.Turns();
        await f.RequireHeld(1, Refusal);
        await f.ToDeadline(); await f.Turns();
        await f.RequireHeld(2, Refusal);
    }

    // A PC file another program holds open refuses its rename.
    private static async Task LocalRefusal()
    {
        await using var f = await Renamed(onPc: false);
        using (File.Open(f.Pc.At("pair/old"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await f.Turns();
            Console.WriteLine($"Refused PC rename: {f.LocalFailures} attempts in {TurnLimit} turns at one time");
            Check.Require(f.LocalFailures == 1, $"A refused PC rename ran {f.LocalFailures} times without waiting");
            await f.RequireHeld(0, nameof(TextKey.FailLocalInUse));
        }
        await f.ToDeadline(); await f.Turns(1);
        Check.Require(File.Exists(f.Pc.At("pair/new")) && !File.Exists(f.Pc.At("pair/old")), "The PC rename did not finish at its deadline");
    }

    // The new folder's children come due before the retried folder; the rename must still carry them.
    private static async Task Folder()
    {
        await using var f = await Renamed(folder: true);
        await f.Turns();
        await f.RequireHeld(1, Refusal);
        await f.Db.Pairs.RetryAsync(f.Pair.Id, "old", default);
        await f.Turns(TurnLimit, rows: 1);
        await f.RequireHeld(2, Refusal);
    }

    // An edit of the old name seen while a rate limited request is out wakes both names: the move no longer stands.
    private static Task SourceChange() => EditedDuringTheMove(new(Outcome.Transient, null, nameof(TextKey.WaitTooManyRequests), TimeSpan.FromSeconds(7)),
        "An edit of the old name during the request waited for the move's deadline");

    private static async Task EditedDuringTheMove(WriteResult answer, string failure)
    {
        await using var f = await Renamed();
        f.Cloud.Move = _ => {
            f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("old", Remote with { Rev = "edited", Hash = "edited" })], null, default).GetAwaiter().GetResult();
            return answer;
        };
        await f.Turns(1);
        Check.Require(f.Cloud.Moves.Count == 1 && f.Due("OLD") && f.Due("NEW"), failure);
    }

    // The attempts of a blocked move are its own: the renamed file's first failed upload waits the first retry time.
    private static async Task ArrivalRetry()
    {
        await using var f = await Renamed();
        for (var sent = 1; sent <= 4; sent++) { await f.Turns(); await f.ToDeadline(); }
        f.Cloud.Move = _ => new(Outcome.Done, Remote with { Rev = "moved" }, null, null);
        await f.Turns(1);
        File.WriteAllBytes(f.Pc.At("pair/new"), [1, 2]);
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("new", LocalStat.Read(f.Pc.At("pair/new")))], null, default);
        await f.Turns(1);
        var first = SettingsParser.Load().Backoff.RetryDelay(1, () => 1);
        Check.Require(f.Cloud.Moves.Count == 5 && f.uploads == 1 && (await f.Deadlines())["NEW"] <= f.Db.NowMs + (long)first.TotalMilliseconds, "The first failed upload of the new name waited as if it had failed before");
    }

    // The old name was edited in Dropbox, so no move is made: the new name's own failed upload keeps its own deadline.
    private static async Task ArrivalWait()
    {
        await using var f = await Renamed();
        File.WriteAllBytes(f.Pc.At("pair/new"), [1]);
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("new", LocalStat.Read(f.Pc.At("pair/new"))! with { FileId = Local.FileId })], null, default);
        var arrival = f.Row("new")!; var due = f.Db.NowMs + 60_000;
        await f.Db.Base.RecordAsync(f.Pair.Id, [new(arrival, RecordKind.Failed, arrival.Local, null, null, Refusal, due)], default);
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("old", Remote with { Rev = "edited", Hash = "edited" })], null, default);
        Check.Require(f.Read().Moves.Count == 1, "The due old name did not find its waiting new name");
        await f.Turns(1);
        Check.Require(f.Cloud.Moves.Count == 0 && f.Cloud.Deletes.Count == 0 && !f.Due("OLD"), "The edited old name was not decided on its own");
        Check.Require(f.uploads == 0 && f.Row("new")!.Tries == 1 && (await f.Deadlines())["NEW"] == due, "A declined move ran the new name before its own deadline");
    }

    // The new name failed on its own before the move was known: holding it for the move keeps that notice.
    private static async Task ArrivalNotice()
    {
        await using var f = await Renamed();
        var arrival = f.Row("new")!;
        await f.Db.Base.RecordAsync(f.Pair.Id, [new(arrival, RecordKind.Failed, arrival.Local, null, null, nameof(TextKey.FailLocalInUse), f.Db.NowMs + 60_000)], default);
        await f.Turns();
        Check.Require(f.Cloud.Moves.Count == 1 && f.Read().Rows.Count == 0 && f.Row("new")!.LastError == nameof(TextKey.FailLocalInUse) && f.Row("old")!.LastError == Refusal, "The waiting move wiped the notice of its new name");
        Check.Require((await f.Db.Pairs.RetryAsync(f.Pair.Id, "new", default)).Found && f.Due("OLD") && f.Due("NEW"), "A Retry of the new name still waited for the old one");
    }

    // The old name is edited, or gone, while the move waits: no move stands any more, so the new name is not held for its time.
    private static async Task SourceEnds()
    {
        foreach (var gone in new[] { false, true })
        {
            await using var f = await Renamed();
            await f.Turns();
            await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("old", gone ? null : Remote with { Rev = "edited", Hash = "edited" })], null, default);
            Check.Require(f.Due("OLD") && f.Due("NEW"), $"The new name still waited for a move that no longer stands: gone {gone}");
        }
    }

    // The old folder is gone on both sides while its rename waits: what is below the new folder is no longer held either.
    private static async Task FolderEnds()
    {
        await using var f = await Renamed(folder: true);
        await f.Turns();
        Check.Require(!f.Due("NEW/CHILD"), "A name below the waiting new folder stayed due");
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("old", null)], null, default);
        Check.Require(f.Due("OLD") && f.Due("NEW"), "The new folder still waited for a move that no longer stands");
        await f.Turns(1);
        Check.Require(f.Due("NEW/CHILD"), "A name below the new folder still waited for a move that no longer stands");
    }

    // The PC's old name is a link that is skipped, so Dropbox's rename is no move here: the new name is decided on its own.
    private static async Task SkippedSource()
    {
        await using var f = await Renamed(onPc: false);
        File.SetAttributes(f.Pc.At("pair/old"), FileAttributes.Offline); // Skipped on the disk too, where each try looks.
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("old", LocalFacts.Unread(false, TextKey.SkipLink))], null, default);
        await f.Turns();
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("new", Remote with { Rev = "edited", Hash = "edited" })], null, default);
        await f.RequireDecidedAlone("a skipped old name");
    }

    // The old name was edited in Dropbox, so no move is made; its failed download does not hold the new name when that is saved again.
    private static async Task FailedSource()
    {
        await using var f = await Renamed();
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("old", Remote with { Rev = "edited", Hash = "edited" })], null, default);
        await f.Turns();
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("new", Local with { MtimeTicks = Local.MtimeTicks + TimeSpan.TicksPerSecond })], null, default);
        await f.RequireDecidedAlone("the failed download of the old name");
    }

    // A changed new folder waits with the refused rename, as a changed new file does.
    private static async Task FolderArrival()
    {
        await using var f = await Renamed(folder: true);
        await f.Turns();
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("new", new(true, 8, 0, 1))], null, default);
        await f.Turns();
        await f.RequireHeld(1, Refusal);
        await f.ToDeadline(); await f.Turns();
        await f.RequireHeld(2, Refusal);
    }

    // Dropbox refuses because the old name changed, and the feed records that change first: both names are due.
    private static Task RefusedAfterChange() => EditedDuringTheMove(new(Outcome.Changed, null, null, null),
        "A move refused for an edit of the old name left one name waiting");

    // The other side cannot use the new name, so both names wait without a time. Another item then takes the old name:
    // the turn that decides the old name decides the new name too, which gets its own notice.
    private static async Task TakenName()
    {
        var failures = new List<Exception>();
        foreach (var (onPc, folder, notice) in new[] {
            (false, false, nameof(TextKey.FailNameForbidden)), (false, true, nameof(TextKey.FailNameForbidden)), (true, false, Refusal), (true, true, nameof(TextKey.FailRemoteUnreadable)) })
            try
            {
                var to = onPc ? "new" : "bad?";
                await using var f = await Renamed(onPc: onPc, folder: folder, to: to, onDisk: true);
                f.Cloud.Move = _ => new(Outcome.Permanent, null, nameof(TextKey.FailNameForbidden), null);
                f.Cloud.CreateParent = Outcome.Permanent;
                await f.Turns();
                var sent = f.Cloud.Moves.Count;
                Check.Require(f.Read().Rows.Count == 0 && (await f.Deadlines())[PathNames.Key(to)] == long.MaxValue && f.Row(to)!.LastError == null &&
                    SavedNotice.Read(f.Row("old")!.LastError).Reason == nameof(TextKey.FailNameForbidden), "The two names did not wait together without a time");
                if (onPc)
                {
                    if (!folder) File.WriteAllBytes(f.Pc.At("pair/old"), [2, 3]);
                    await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("old", folder ? new(true, 9, 0, 0) : LocalStat.Read(f.Pc.At("pair/old")))], null, default);
                }
                else await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("old", folder ? new(true, "other", null, null, 0, 0) : Remote with { Id = "other" })], null, default);
                await f.Turns(1);
                Check.Require(f.Row(to) is { Tries: 1 } alone && alone.LastError == notice, $"The new name stayed silent: {f.Row(to)!.LastError ?? "no notice"}, {f.Row(to)!.Tries} tries");
                Check.Require(f.Read().Rows.Count == 0 && f.Cloud.Moves.Count == sent && f.Cloud.Deletes.Count == 0, "The taken old name was not decided in that turn, or something was moved or deleted");
            }
            catch (Exception e) { failures.Add(new InvalidDataException($"on the PC {onPc}, folder {folder}", e)); }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    // A second synced name of the same PC file waits for a reason of its own: the end of the refused rename leaves its time alone.
    private static async Task SecondNameWait()
    {
        await using var f = await Renamed();
        var link = Remote with { Id = "link" };
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("link", Local)], null, default);
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("link", link)], null, default);
        await f.Db.Base.RecordAsync(f.Pair.Id, [new(f.Row("link")!, RecordKind.Synced, Local, link, null, null, 0)], default);
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("link", link with { Rev = "edited", Hash = "edited" })], null, default);
        var row = f.Row("link")!; var due = f.Db.NowMs + 600_000;
        await f.Db.Base.RecordAsync(f.Pair.Id, [new(row, RecordKind.Waiting, row.Local, row.Remote, null, null, due)], default);
        await f.Turns();
        Check.Require(f.Cloud.Moves.Count == 1 && !f.Due("NEW"), "The refused rename did not wait beside the second name");
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("old", Local with { FileId = 9, Size = 2 })], null, default);
        Check.Require(f.Due("OLD") && f.Due("NEW") && !f.Due("LINK"), "The taken old name did not end exactly the wait of its new name");
        await f.Turns(1);
        Check.Require((await f.Deadlines())["LINK"] == due && f.Row("link")!.Tries == 0, "The second name lost its own wait");
    }

    /// <summary>A synced item "old" that one side has renamed; the other side refuses the rename. On disk: the PC holds the file where its facts say.</summary>
    private static async Task<RefusedMoveCheck> Renamed(Func<PairDef, PathScope>? scope = null, bool onPc = true, bool folder = false, string to = "new", bool onDisk = false)
    {
        var f = new RefusedMoveCheck { scope = scope ?? (p => new(p)) };
        (f.Pair, f.account) = await RepairChecks.Bound(f.Pc);
        f.Cloud.Move = _ => new(Outcome.Permanent, null, Refusal, null);
        f.Cloud.Upload = _ => { f.uploads++; return Task.FromResult(new WriteResult(Outcome.Permanent, null, Refusal, null)); };
        f.Db = await Db.OpenAsync(f.Pc.At("fixture.db"), default, f.clock); await f.Db.Pairs.AddAsync(f.Pair, default);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.feed = new(f.Pair, () => new(f.Pair), f.account, f.Db.Observed);
        f.running = f.feed.RunAsync(f.account.Snapshot(f.Pair.RemoteRoot).Cursor, () => ready.TrySetResult(), f.stop.Token);
        try { await Check.Within("the first page of the feed", ct => Task.WhenAny(ready.Task, f.running).Unwrap().WaitAsync(ct)); }
        catch { await f.DisposeAsync(); throw; }

        var local = Local; var remote = Remote;
        if (!onPc || onDisk)
        {
            var at = f.Pc.At("pair/" + (onPc ? to : "old") + (folder ? "/child" : ""));
            Directory.CreateDirectory(Path.GetDirectoryName(at)!); File.WriteAllBytes(at, [1]); local = LocalStat.Read(at)!;
        }
        var items = folder
            ? new (string Under, LocalFacts Local, RemoteFacts Remote)[] { ("", new(true, 8, 0, 0), new(true, "folder", null, null, 0, 0)), ("/child", local, remote) }
            : [("", local, remote)];
        var observed = f.Db.Observed; var id = f.Pair.Id;
        await observed.ApplyLocalAsync(id, [.. items.Select(i => new LocalSeen("old" + i.Under, i.Local))], null, default);
        await observed.ApplyRemoteAsync(id, [.. items.Select(i => new RemoteSeen("old" + i.Under, i.Remote))], null, default);
        await f.Db.Base.RecordAsync(id, [.. items.Select(i => new Recorded(f.Row("old" + i.Under)!, RecordKind.Synced, i.Local, i.Remote, null, null, 0))], default);
        if (onPc) await observed.ApplyLocalAsync(id, [.. items.SelectMany(i => new LocalSeen[] { new("old" + i.Under, null), new(to + i.Under, i.Local) })], null, default);
        else await observed.ApplyRemoteAsync(id, [.. items.SelectMany(i => new RemoteSeen[] { new("old" + i.Under, null), new(to + i.Under, i.Remote) })], null, default);
        return f;
    }
    private ItemRow? Row(string path) => Db.Pairs.Find(Pair.Id, PathNames.Key(path));
    private DueBatch Read(int rows = int.MaxValue) => DueBatch.Read(Db, Pair.Id, Db.NowMs, rows, default).Batch;
    private async Task<Dictionary<string, long>> Deadlines()
    {
        var deadlines = new Dictionary<string, long>();
        await foreach (var dirty in Db.Observed.DirtyKeysAsync(Pair.Id, default)) deadlines.Add(dirty.Key, dirty.NextTryMs);
        return deadlines;
    }
    private bool Due(string key) => Read().Rows.Any(r => r.Key == key);
    /// <summary>Runs the loop's turns, planner and actor included, while rows are due and at most <paramref name="limit"/> times.</summary>
    private async Task Turns(int limit = TurnLimit, int rows = int.MaxValue)
    {
        var settings = SettingsParser.Load();
        var log = new RepairChecks.Log(line => { if (line.StartsWith("Failed\tMoveLocal\t", StringComparison.Ordinal)) LocalFailures++; });
        await using var volume = new VolumeFeed(Path.GetPathRoot(Pair.LocalRoot)!, Db.Observed, log);
        var loop = new PairLoop(Pair, Db, volume, PcUser.Device(), _ => new((account, Cloud)), settings, log, clock);
        var actor = new Actor(Pair, () => scope(Pair), Db.Observed, Db.Base, PcUser.Device(), account, Cloud, settings, log, clock, () => Relists++);
        for (var i = 0; i < limit && Read(rows) is { Rows.Count: > 0 } batch; i++)
            await BatchPlanner.Turn(loop, actor, batch, account, feed, true, false, clock.GetUtcNow(), Db, settings, log, new(), default);
    }
    private async Task ToDeadline()
    {
        var due = DateTimeOffset.FromUnixTimeMilliseconds((await Deadlines())["OLD"]);
        using var timer = clock.CreateTimer(_ => { }, null, due - clock.GetUtcNow(), Timeout.InfiniteTimeSpan);
        clock.AdvanceToNextTimer();
    }
    private async Task Reopen()
    {
        await Db.DisposeAsync();
        Db = await Db.OpenAsync(Pc.At("fixture.db"), default, clock);
    }
    /// <summary>The move was sent this often and nothing else was; both names are quiet until one time, when the move stands again, with this one notice or none.</summary>
    private async Task RequireHeld(int sent, string? notice)
    {
        Check.Require(Cloud.Moves.Count == sent, $"The move was sent {Cloud.Moves.Count} times instead of {sent}");
        Check.Require(Cloud.Deletes.Count == 0 && uploads == 0, "A waiting move was taken apart into a deletion and an upload");
        Check.Require(Read().Rows.Count == 0, "A name of the waiting move stayed due");
        var deadlines = await Deadlines(); var due = deadlines["OLD"];
        var then = DueBatch.Read(Db, Pair.Id, due, int.MaxValue, default).Batch;
        // A deadline of the new name's own that is later stays with it; the due old name still finds it.
        Check.Require(due > Db.NowMs && DueBatch.Read(Db, Pair.Id, Db.NowMs, int.MaxValue, default).NextDueMs == due && DueBatch.Read(Db, Pair.Id, due - 1, int.MaxValue, default).Batch.Rows.Count == 0 &&
            then.Moves.Any(m => m.From.Key == "OLD" && m.To.Key == "NEW") && new[] { "OLD", "NEW" }.Where(k => deadlines[k] <= due).All(then.Rows.Select(r => r.Key).Contains), "The two names wait for different times");
        var notices = new List<Notice>();
        await foreach (var n in Db.Pairs.NoticesAsync(Pair.Id, default)) notices.Add(n);
        Check.Require(notices.Select(n => (n.Path, n.Error)).SequenceEqual(notice == null ? [] : [("old", notice)]), "The waiting move did not hold exactly its one notice");
    }
    /// <summary>The changed new name is due and gets its own next try, while the old name waits for something that is no move.</summary>
    private async Task RequireDecidedAlone(string source)
    {
        var tries = Row("new")!.Tries;
        Check.Require(!Due("OLD") && Due("NEW"), $"The new name waited for {source}");
        await Turns(1);
        var next = (await Deadlines())["NEW"];
        Check.Require(Cloud.Moves.Count == 0 && Row("new")!.Tries == tries + 1 && next > Db.NowMs && next < long.MaxValue, $"The new name was held for {source} instead of being tried");
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { await Db.DisposeAsync(); stop.Dispose(); Pc.Dispose(); }
    }
}
