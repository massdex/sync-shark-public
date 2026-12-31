using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Convergence;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A pair on a real PC folder and a fake account whose checks decide what is observed, and when, and run the loop's own turns.</summary>
internal sealed class SyncedPair : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    internal readonly PcUser pc = new();
    internal readonly List<string> sent = [], failed = [];
    internal FakeDropbox cloud = null!;
    internal PairDef pair = null!;
    internal Db db = null!;
    private RemoteFeed.RemoteFeed feed = null!;
    private Task running = Task.CompletedTask;
    // The clock of the store, the loop and the actor once the check holds it; the account goes on by the real one.
    private FakeTimeProvider? held;
    /// <summary>Takes the Dropbox writes of the turns instead of the account.</summary>
    internal IRemoteWriter? Writer { get; set; }
    /// <summary>Answers the Dropbox reads of the turns instead of the account.</summary>
    internal IRemoteReader? Reader { get; set; }
    /// <summary>Takes the changes on the PC instead of this machine's own files.</summary>
    internal ILocalFiles Files { get; set; } = PcUser.Device();

    /// <summary>How Dropbox's feed lists an item that the account holds; as it is when null.</summary>
    internal Func<RemoteFacts, RemoteFacts>? Listed { get; set; }
    /// <summary>Runs after each turn, when its results are recorded and Dropbox's feed has not answered them yet.</summary>
    internal Func<Task>? AfterTurn { get; set; }

    /// <summary>The most rows one turn decides.</summary>
    internal int TurnSize { get; set; } = int.MaxValue;

    private volatile PathScope published = null!;
    internal PathScope Published => published;
    internal PathScope Saved() => new(db.Pairs.Find(pair.Id)!);
    internal async Task Publish(Task save)
    {
        await save;
        published = Saved();
    }

    /// <summary>A first sync of the whole pair whose scan is over.</summary>
    internal Task Range(FirstRunPolicy differs, OneSidePolicy oneSide) =>
        Publish(db.Pairs.SetRulesAsync(pair.Id, r => r with { FirstSyncs = [new("", differs, oneSide, Scanned: true)] }, default));

    internal Task Exclude(params string[] paths) => Publish(db.Pairs.SetRulesAsync(pair.Id, r => r with { Exclusions = [.. paths.Select(p => new Exclusion(p))] }, default));

    /// <summary>A pair whose files, and the folders above them, are the same on both sides and recorded as synced. A name that ends with a slash is an empty folder.</summary>
    internal static Task<SyncedPair> Synced(params string[] files) => Synced(_ => [1], files);

    /// <summary>Runs a check on a synced folder of 50 files and on one of 500. It gets the pair, the number of files, and the statements since it last asked.</summary>
    internal static async Task AtTwoSizes(string folder, Func<SyncedPair, int, Func<int>, Task> check)
    {
        foreach (var files in new[] { 50, 500 })
        {
            var statements = 0;
            await Harness.SqlTrace.TraceOpened(_ => Interlocked.Increment(ref statements), async () =>
            {
                await using var f = await Synced([.. Enumerable.Range(0, files).Select(i => folder + "/" + i)]);
                await check(f, files, () => Interlocked.Exchange(ref statements, 0));
            });
        }
    }

    /// <summary>The same with a content for each file, by its name.</summary>
    internal static async Task<SyncedPair> Synced(Func<string, byte[]> content, string[] files)
    {
        var f = new SyncedPair();
        (f.pair, var quiet) = await RepairChecks.Bound(f.pc);
        f.cloud = new(TimeProvider.System) { Clock = (TimeSpan.Zero, TimeSpan.Zero) }; f.cloud.User.CreateFolder("/Parent");
        f.db = await Db.OpenAsync(f.pc.At("fixture.db"), default); await f.db.Pairs.AddAsync(f.pair, default);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.feed = new(f.pair, quiet, f.db.Observed, new(1)); // An account of its own: the checks decide what is observed, and when.
        f.running = f.feed.RunAsync(quiet.Snapshot(f.pair.RemoteRoot).Cursor, () => ready.TrySetResult(), f.stop.Token);
        await ready.Task.WaitAsync(Check.HangLimit);
        string[] empty = [.. files.Where(p => p.EndsWith('/')).Select(p => p[..^1])]; files = [.. files.Where(p => !p.EndsWith('/'))];
        string[] folders = [.. files.Concat(empty).SelectMany(PathNames.Ancestors).Concat(empty).Distinct().OrderBy(p => p.Length)], names = [.. folders, .. files];
        foreach (var folder in folders) { Directory.CreateDirectory(f.At(folder)); f.cloud.User.CreateFolder("/Parent/" + folder); }
        foreach (var file in files)
        {
            var bytes = content(file);
            System.IO.File.WriteAllBytes(f.At(file), bytes);
            // Sync Shark leaves a synced file with one time on both sides.
            System.IO.File.SetLastWriteTimeUtc(f.At(file), DateTimeOffset.FromUnixTimeSeconds(f.cloud.User.Create("/Parent/" + file, bytes).Modified).UtcDateTime);
            // Rights of its own: a change of the folder's rights leaves no change of the file in the journal.
            var info = new FileInfo(f.At(file)); var rights = info.GetAccessControl();
            rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: true); info.SetAccessControl(rights);
        }
        await f.Observe([.. names.Select(f.Seen)]);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [.. await Task.WhenAll(names.Select(async n => new RemoteSeen(n, await f.InDropbox(n))))], null, default);
        await f.db.Base.RecordAsync(f.pair.Id, [.. names.Select(n => f.Row(n)!).Select(r => new Recorded(r, RecordKind.Synced, r.Local, r.Remote, null, null, 0))], default);
        f.published = new(f.pair);
        return f;
    }

    internal string At(string path) => pc.At("pair/" + path);
    internal LocalSeen Seen(string path) => new(path, LocalStat.Read(At(path)));
    internal ItemRow? Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path));
    internal Task Observe(params LocalSeen[] seen) => db.Observed.ApplyLocalAsync(pair.Id, seen, null, default);
    internal async Task<RemoteFacts?> InDropbox(string path) => (await cloud.ReadOneAsync("/Parent/" + path, default)).Facts;

    /// <summary>What Dropbox holds now and what it no longer holds, as its feed reports it.</summary>
    internal async Task ObserveDropbox()
    {
        var now = cloud.Snapshot(pair.RemoteRoot).Entries.Select(e => (Path: PathNames.RelativeUnderDropboxRoot(pair.RemoteRoot, e.Path), e.Facts)).Where(e => e.Path is { Length: > 0 }).Select(e => new RemoteSeen(e.Path!, e.Facts is { } facts && Listed != null ? Listed(facts) : e.Facts)).ToList();
        var there = now.Select(e => PathNames.Key(e.Path)).ToHashSet();
        await foreach (var row in db.Observed.SubtreeAsync(pair.Id, "", default)) if (row.Remote != null && !there.Contains(row.Key)) now.Insert(0, new(row.Path, null));
        await db.Observed.ApplyRemoteAsync(pair.Id, now, null, default);
    }

    /// <summary>The app ends right after this effect, before anything of it is recorded.</summary>
    internal async Task StopAfter(string effect)
    {
        using var ended = new CancellationTokenSource();
        try { await Turns(ended, effect); } catch (OperationCanceledException) when (ended.IsCancellationRequested) { sent.Clear(); await ObserveDropbox(); return; }
        throw new InvalidDataException($"{effect} was not done, but {string.Join(", ", sent)}");
    }

    /// <summary>The app is closed and started again: what comes next knows only what was stored. The feed reads an account in which nothing changes, so it does not miss the closed store.</summary>
    internal async Task Reopen()
    {
        await db.DisposeAsync();
        db = await Db.OpenAsync(pc.At("fixture.db"), default, Clock);
    }

    private TimeProvider Clock => (TimeProvider?)held ?? TimeProvider.System;

    /// <summary>From now on the clock stands, however slow the PC is, and moves only by <see cref="TimePasses"/>.</summary>
    internal async Task HoldClock()
    {
        held = new();
        TimePasses(DateTimeOffset.UtcNow - held.GetUtcNow());
        await Reopen();
    }

    /// <summary>Moves a held clock; the real one goes on by itself.</summary>
    internal void TimePasses(TimeSpan time)
    {
        if (held == null) return;
        using var timer = held.CreateTimer(_ => { }, null, time, Timeout.InfiniteTimeSpan);
        held.AdvanceToNextTimer();
    }

    internal Task Turns() => Turns(null, null);

    /// <summary>Runs the turns in which Dropbox has to be busy as the check has set it up.</summary>
    internal async Task BusyTurns()
    {
        await Turns();
        Check.Require(cloud.Faults.PendingCount == 0, "Dropbox was never asked while it was busy: " + string.Join(", ", sent));
    }

    /// <summary>The item that a busy Dropbox refused waits exactly as long as Dropbox asked, and on the held clock that time passes.</summary>
    internal async Task NamedWaitPasses(string path)
    {
        var key = PathNames.Key(path);
        var next = await db.Observed.DirtyKeysAsync(pair.Id, default).Where(d => d.Key == key).Select(d => (long?)d.NextTryMs).SingleOrDefaultAsync();
        Check.Require(next - db.NowMs == (long)cloud.RetryAfter.TotalMilliseconds, $"{path} waits {next - db.NowMs} ms instead of the {cloud.RetryAfter} that Dropbox asked for");
        TimePasses(cloud.RetryAfter);
    }

    /// <summary>Runs the loop's turns, planner and actor included, while rows are due; Dropbox answers each one through its feed.</summary>
    private async Task Turns(CancellationTokenSource? ended, string? last)
    {
        var settings = SettingsParser.Load();
        var log = new RepairChecks.Log(line => { var part = line.Split(LogLine.FieldSeparator); if (part is ["Failed", var tried, var item, ..]) failed.Add(tried + " " + item); if (part is not ["Effect", var op, var path, ..]) return; sent.Add(op + " " + path); if (sent[^1] == last) { ended!.Cancel(); ended.Token.ThrowIfCancellationRequested(); } });
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        var loop = new PairLoop(pair, db, volume, Files, _ => new((Reader ?? cloud, cloud)), settings, log, Clock);
        var actor = new Actor(pair, () => published, db.Observed, db.Base, Files, Reader ?? cloud, Writer ?? cloud, settings, log, Clock, () => { }, savedScope: Saved);
        DueBatch Read() => DueBatch.Read(db, pair.Id, db.NowMs, TurnSize, default).Batch;
        // The limit holds inside a turn too; the app's end, when it comes, is not a timeout.
        string due = "";
        await Check.Within("the turns end", async ct =>
        {
            while (Read() is { Rows.Count: > 0 } batch)
            {
                published = batch.Scope;
                due = string.Join(", ", batch.Rows.Select(r => r.Path));
                ct.ThrowIfCancellationRequested();
                await BatchPlanner.Turn(loop, actor, batch, cloud, feed, true, false, Clock.GetUtcNow(), db, settings, log, new(), ct);
                if (AfterTurn != null) await AfterTurn();
                await ObserveDropbox();
            }
        }, ended?.Token ?? default, () => "still due " + due);
    }

    /// <summary>Turns run until nothing waits for a next try of its own.</summary>
    internal Task Settled() => Check.Within("nothing is due", async ct =>
    {
        do { ct.ThrowIfCancellationRequested(); await Turns(); await Task.Yield(); } while (await db.Observed.NextDueAsync(pair.Id, ct) is not (null or long.MaxValue));
    }, default, () => string.Join(", ", sent));

    /// <summary>Runs the check with the pair attached to the real change journal; its argument waits until everything so far is observed. A check that needs a reader of its own opens it.</summary>
    internal async Task Journal(Func<Func<Task>, Task> check, Action? unobserved = null, Func<ILog, VolumeFeed>? open = null)
    {
        var trouble = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(trouble.Enqueue);
        await using var volume = open?.Invoke(log) ?? new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        var start = volume.Head(); unobserved?.Invoke();
        await volume.AttachAsync(pair, () => new(db.Pairs.Find(pair.Id)!), start, () => { }, (cause, _) => throw new InvalidDataException(cause), default);
        using var ended = new CancellationTokenSource();
        var pump = volume.RunAsync(ended.Token);
        try
        {
            await check(async () =>
            {
                var head = volume.Head();
                await volume.ReachedAsync(pair.Id, head).WaitAsync(Check.HangLimit);
                Check.Require(volume.CaughtUp(pair.Id, head), "The change journal was not recorded: " + string.Join(" | ", trouble));
            });
        }
        finally { ended.Cancel(); try { await pump.WaitAsync(Check.HangLimit); } catch (OperationCanceledException) when (ended.IsCancellationRequested) { } }
    }

    internal async Task Denied(string path, uint mask, Func<Task> check)
    {
        var rights = TestDoubles.AclFixture.Deny(At(path), mask);
        try { await check(); }
        finally { TestDoubles.AclFixture.Restore(At(path), rights); }
    }

    /// <summary>Exactly this was sent or done, in any order, and Dropbox still has these items.</summary>
    internal async Task RequireSent(string[] effects, params string[] kept)
    {
        var rows = await db.Observed.SubtreeAsync(pair.Id, "", default).Select(r => $"{r.Path} PC={r.Local?.FileId}/{r.Local?.Size} Dropbox={r.Remote?.Id} synced={r.Base?.LocalFileId}").ToArrayAsync();
        TreeCompare.Multiset(effects, sent, $"Sent [{string.Join(", ", sent)}] with {string.Join("; ", rows)}");
        foreach (var path in kept) Check.Require(await InDropbox(path) != null, "Dropbox lost " + path);
        sent.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await running.WaitAsync(Check.HangLimit); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await db.DisposeAsync(); stop.Dispose(); pc.Dispose();
    }
}
