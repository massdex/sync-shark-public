using System.Reflection;
using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Loop;

/// <summary>The scan of one folder that syncs again is newer than what the observer has told: what it no longer finds is deleted in Dropbox only when nothing says that it was moved. What changes in Dropbox while it runs is newer than the scan.</summary>
internal static class ScannedRangeCheck
{
    public static Task Run() => Check.All([new(nameof(FolderGoneIntoUnreadFolder), FolderGoneIntoUnreadFolder), new(nameof(MovedOutDuringTheScan), MovedOutDuringTheScan), new(nameof(DeletedBehindTheScan), DeletedBehindTheScan),
        ..from folder in new[] { true, false } select new Check($"{nameof(NameTakenBeforeTheScan)}, left out is a {(folder ? "folder" : "file")}", () => NameTakenBeforeTheScan(folder)),
        ..from observer in Enum.GetValues<Observer>() from pressed in new[] { false, true } select new Check($"{nameof(MovedBeforeTheObserverTold)}, observer {observer}, Retry pressed {pressed}", () => MovedBeforeTheObserverTold(observer, pressed)),
        ..from folder in new[] { true, false } select new Check($"{nameof(NameTakenBehindTheScan)}, left out is a {(folder ? "folder" : "file")}", () => NameTakenBehindTheScan(folder)),
        ..from change in Enum.GetValues<InDropbox>() from differs in Enum.GetValues<FirstRunPolicy>() select new Check($"{change} in Dropbox behind the scan, {differs}", () => ChangedInDropboxBehindTheScan(change, differs))]);

    private enum InDropbox { Edited, Made, Deleted, Renamed }

    // The folder that syncs again was moved into a folder that cannot be listed. Where no change history tells it, the walk does: it looks into the unread folders.
    private static async Task FolderGoneIntoUnreadFolder()
    {
        await using var f = await SyncedPair.Synced("F/f", "U/x");
        var original = (await f.InDropbox("F/f"))!; var number = f.Row("F")!.Local!.FileId;
        var range = await MovedIntoRangeCheck.SyncAgain(f, "F", OneSidePolicy.RespectDeletes);
        Directory.Move(f.At("F"), f.At("U/F"));
        await f.Observe(new LocalSeen("U", LocalFacts.Unread(true, listedId: f.Row("U")!.Local!.FileId)));
        await MovedIntoRangeCheck.Listed(f, range, volume =>
        {
            var observer = DispatchProxy.Create<ILocalObserver, Looking>(); var looking = (Looking)(object)observer;
            looking.Volume = volume; looking.Held = new("F", LocalFacts.Unread(true, listedId: number));
            return observer;
        });
        await f.Turns();
        await f.RequireSent([], "F/f");
        await f.Observe(f.Seen("U"), new("F", null), f.Seen("U/F"), f.Seen("U/F/f"));
        await f.Settled();
        Check.Require((await f.InDropbox("U/F/f"))?.Id == original.Id && await f.InDropbox("F") == null, "The folder was not moved in Dropbox: " + string.Join(", ", f.sent));
    }

    /// <summary>The PC's observer, whose walk also names what now stands in an unread folder, as the one of a phone does.</summary>
    public class Looking : DispatchProxy
    {
        internal ILocalObserver Volume = null!;
        internal LocalSeen Held = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var result = method!.Invoke(Volume, BindingFlags.DoNotWrapExceptions, null, args, null);
            return result is IAsyncEnumerable<WalkBatch> walk ? Named(walk) : result;
        }
        private async IAsyncEnumerable<WalkBatch> Named(IAsyncEnumerable<WalkBatch> walk)
        {
            await foreach (var batch in walk) yield return batch;
            yield return new([Held], []);
        }
    }

    // A file leaves the folder while the running pair scans it, and the change history tells of that only later.
    private static async Task MovedOutDuringTheScan()
    {
        await using var f = await SyncedPair.Synced("F/a", "F/b", "N/x");
        var original = (await f.InDropbox("F/a"))!;
        var observer = DispatchProxy.Create<ILocalObserver, Behind>(); var behind = (Behind)(object)observer;
        behind.Moved = () => File.Move(f.At("F/a"), f.At("N/a"));
        await Running(f, OneSidePolicy.RespectDeletes, volume => { behind.Volume = volume; return observer; }, _ => behind.At, async (_, sent, Until) =>
        {
            await Until("the folder is scanned", () => Task.FromResult(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is not [{ Scanned: false }]));
            // A file from Dropbox ends each turn; the second one shows that the turn of the first is over.
            foreach (var name in new[] { "1", "2" }) { f.cloud.User.Create("/Parent/" + name, [3]); await Until(name + " is synced", () => Task.FromResult(f.Row(name)?.Base != null)); }
            Check.Require(await f.InDropbox("F/a") == original && !sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)), "The moved file was deleted in Dropbox before the change history was read: " + string.Join(", ", sent));
            await f.Observe(new("F/a", null), f.Seen("N/a")); behind.CatchUp();
            await Until("the file is moved", async () => (await f.InDropbox("N/a"))?.Id == original.Id);
        });
    }

    // The scan has passed a file when it is deleted, and the change history tells of that before the scan is stored: the deletion is not undone by it.
    private static async Task DeletedBehindTheScan()
    {
        await using var f = await SyncedPair.Synced("F/a", "F/b");
        var observer = DispatchProxy.Create<ILocalObserver, Passed>(); var passed = (Passed)(object)observer;
        await Running(f, OneSidePolicy.KeepEverything, volume => { passed.Volume = volume; return observer; }, volume => volume.Head(), async (volume, sent, Until) =>
        {
            passed.After = async () => { File.Delete(f.At("F/a")); await Until("the deletion is recorded", () => Task.FromResult(f.Row("F/a")?.Local == null)); };
            using var ended = new CancellationTokenSource(); var pump = volume.RunAsync(ended.Token);
            await Until("the file is deleted in Dropbox", async () => await f.InDropbox("F/a") == null);
            Check.Require(await f.InDropbox("F/b") != null && !File.Exists(f.At("F/a")), "Another file went, or the deleted one came back: " + string.Join(", ", sent));
            ended.Cancel(); try { await pump; } catch (OperationCanceledException) when (ended.IsCancellationRequested) { }
        });
    }

    // The turn has read its rules, and the scan is not open yet. A round of the observer ends in between: the left-out item is out of the folder, and a known
    // folder has its name. A scan by the rules of the turn does not look into that folder, and what is in it would be deleted in Dropbox.
    private static async Task NameTakenBeforeTheScan(bool folder)
    {
        await using var f = await SyncedPair.Synced("F/K/f", "F/x");
        var original = (await f.InDropbox("F/K/f"))!;
        Core.LocalFeed.VolumeFeed observer = null!; string[]? leftOut = null;
        await Running(f, OneSidePolicy.RespectDeletes, volume => observer = volume, volume => volume.Head(), async (volume, sent, Until) =>
        {
            await OldNameOfLeftOutCheck.LeaveOut(f, "F/A", folder);
            using var ended = new CancellationTokenSource(); var pump = volume.RunAsync(ended.Token);
            await Until("the folder has synced again", () => Task.FromResult(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0));
            Check.Require(leftOut is ["C"], "No round ended before the scan opened, or it did not move the exclusion: " + string.Join(", ", leftOut ?? []));
            Check.Require(!sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)), "Something was deleted: " + string.Join(", ", sent));
            Check.Require((await f.InDropbox("F/A/f"))?.Id == original.Id && File.Exists(f.At("F/A/f")), "The file is not on both sides under its new name: " + string.Join(", ", sent));
            Check.Require(await f.InDropbox("C") == null, "The left-out item was sent: " + string.Join(", ", sent));
            ended.Cancel(); try { await pump; } catch (OperationCanceledException) when (ended.IsCancellationRequested) { }
        }, opening: () =>
        {
            Read(); // A folder that is renamed while the observer lists it ends no round.
            TakeName(f);
            if (observer.CaughtUp(f.pair.Id, Read())) leftOut = OldNameOfLeftOutCheck.Rules(f);
        });
        JournalPosition Read()
        {
            var head = observer.Head();
            observer.ReachedAsync(f.pair.Id, head).WaitAsync(Check.HangLimit).GetAwaiter().GetResult(); // The log line of the loop waits, so the loop does.
            return head;
        }
    }

    private enum Observer { NotStarted, PageFails, EndUnreadable }

    // The moves were made while the app was closed, and the observer has not stored them when the pair's loop runs: it has not begun to read, its page fails
    // again and again, or the end of the change history cannot be read. The rest of the pair syncs meanwhile, and the folder is scanned after the moves are stored.
    private static async Task MovedBeforeTheObserverTold(Observer observer, bool pressed)
    {
        await using var f = await SyncedPair.Synced("F/K/f", "F/x");
        var original = (await f.InDropbox("F/K/f"))!;
        var journal = new HeldJournal { Fails = observer == Observer.PageFails, EndFails = observer == Observer.EndUnreadable };
        var asking = DispatchProxy.Create<ILocalObserver, Asking>(); var asked = (Asking)(object)asking; PairLoop loop = null!;
        await Running(f, OneSidePolicy.RespectDeletes, volume => { asked.Volume = volume; return asking; }, volume => new Core.LocalFeed.UsnJournal().Retained(Path.GetPathRoot(f.pair.LocalRoot)!).Tail, async (volume, sent, Until) =>
        {
            await OldNameOfLeftOutCheck.LeaveOut(f, "F/A", folder: true);
            TakeName(f);
            if (pressed) loop.Retry([f.Row("F")!]);
            using var ended = new CancellationTokenSource(); var pump = observer == Observer.NotStarted ? null : volume.RunAsync(ended.Token);
            // A file from Dropbox ends each turn; the second one shows that the turn of the first is over.
            foreach (var name in new[] { "1", "2" }) { f.cloud.User.Create("/Parent/" + name, [3]); await Until(name + " is synced", () => Task.FromResult(f.Row(name)?.Base != null)); }
            var early = f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is not [{ Scanned: false }];
            if (observer == Observer.PageFails && !early)
            {
                // Each failure ends the wait of the loop once: it does not go round without rest, and it does not sleep through a failure.
                await Until("the loop waits for the observer", () => Task.FromResult(loop.Activity is { Kind: PairActivityKind.WaitForObservations, ReadSide: Side.Local }));
                var (waits, failures) = (asked.Waits, journal.Failures);
                await Until("the loop waits again after more failures", () => { volume.TryNow(); return Task.FromResult(journal.Failures >= failures + 5 && asked.Waits > waits); });
                var (again, more) = (asked.Waits - waits, journal.Failures - failures); // The failures are read last, so none that ended a wait is left out.
                Check.Require(again <= more + 1, $"The loop waited {again} times while the page failed {more} times");
            }
            journal.Fails = journal.EndFails = false; pump ??= volume.RunAsync(ended.Token); volume.TryNow();
            await Until("the moves are stored and all is synced", () => { loop.Signal(); return Task.FromResult(volume.CaughtUp(f.pair.Id, volume.Head()) && f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0 && RepairChecks.Quiet(loop, f.db, f.pair, default)); });
            var story = $"scanned before the moves were stored: {early}; left out [{string.Join(", ", OldNameOfLeftOutCheck.Rules(f))}]; sent [{string.Join(", ", sent)}]";
            Check.Require(OldNameOfLeftOutCheck.Rules(f) is ["C"], "The exclusion did not go with the folder: " + story);
            Check.Require(!sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)), "Something was deleted: " + story);
            Check.Require((await f.InDropbox("F/A/f"))?.Id == original.Id && await f.InDropbox("F/K") == null && File.Exists(f.At("F/A/f")) && !Directory.Exists(f.At("F/K")), "The renamed folder is not on both sides under its new name: " + story);
            Check.Require(await f.InDropbox("C") == null && File.Exists(f.At("C/f")), "The left-out folder was sent, or left the PC: " + story);
            Check.Require(!early, "The scan did not wait: " + story);
            ended.Cancel(); try { await pump; } catch (OperationCanceledException) when (ended.IsCancellationRequested) { }
        }, journal: journal, started: started => loop = started);
    }

    /// <summary>The real change journal, whose pages or whose end cannot be read for a time.</summary>
    private sealed class HeldJournal : Core.LocalFeed.IVolumeJournal
    {
        private readonly Core.LocalFeed.UsnJournal real = new();
        internal volatile bool Fails, EndFails;
        internal volatile int Failures;
        public (ulong First, JournalPosition Tail) Retained(string root) => EndFails ? throw new IOException("The end was not read") : real.Retained(root);
        public Task<Core.LocalFeed.NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct)
        {
            if (!Fails) return real.ReadAsync(root, from, end, bytes, ct);
            Interlocked.Increment(ref Failures);
            throw new IOException("The page was not read");
        }
    }

    /// <summary>The PC's observer; it counts how often the loop waits for it.</summary>
    public class Asking : DispatchProxy
    {
        internal Core.LocalFeed.VolumeFeed Volume = null!;
        internal volatile int Waits;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(ILocalObserver.ReachedAsync)) Interlocked.Increment(ref Waits);
            return method.Invoke(Volume, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }

    // The same round ends when the scan has read the folder by the rules it opened with. What it did not look into stays known; a file it looked for and did not find is gone.
    private static async Task NameTakenBehindTheScan(bool folder)
    {
        await using var f = await SyncedPair.Synced("F/K/f", "F/x");
        var range = await MovedIntoRangeCheck.SyncAgain(f, "F", OneSidePolicy.RespectDeletes);
        await OldNameOfLeftOutCheck.LeaveOut(f, "F/A", folder);
        File.Delete(f.At("F/x"));
        var observer = DispatchProxy.Create<ILocalObserver, Passed>(); var passed = (Passed)(object)observer;
        passed.After = async () =>
        {
            TakeName(f);
            await f.Observe(f.Seen("C"), new("F/K", null), f.Seen("F/A")); await f.Observe(f.Seen("F/A/f"));
        };
        await MovedIntoRangeCheck.Listed(f, range, volume => { passed.Volume = (Core.LocalFeed.VolumeFeed)volume; return observer; });
        Check.Require(OldNameOfLeftOutCheck.Rules(f) is ["C"], "The exclusion did not go with the item: " + string.Join(", ", OldNameOfLeftOutCheck.Rules(f)));
        Check.Require(f.Row("F/A/f")?.Local != null, "A file that the scan did not look for was taken for gone");
        Check.Require(f.Row("F/x") is { Local: null, Base: not null }, "A file that is missing in a folder that was scanned was not taken for gone");
    }

    private static void TakeName(SyncedPair f)
    {
        MovedIntoNewFolderCheck.Move(f, "F/A", "C");
        MovedIntoNewFolderCheck.Move(f, "F/K", "F/A");
    }

    // Dropbox has been listed when something changes there, and its feed tells of that before the scan is stored: the change reaches the PC, whoever wins.
    private static async Task ChangedInDropboxBehindTheScan(InDropbox change, FirstRunPolicy differs)
    {
        await using var f = await SyncedPair.Synced("F/a", "F/b");
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var reader = DispatchProxy.Create<IRemoteReader, Overtaken>(); var account = (Overtaken)(object)reader; f.Reader = reader;
        var path = change is InDropbox.Edited or InDropbox.Deleted ? "F/a" : "F/new"; byte[] now = change == InDropbox.Renamed ? [1] : [2, 3];
        account.Cloud = f.cloud; var old = (await f.InDropbox("F/a"))!;
        account.Changed = () =>
        {
            var user = f.cloud.User;
            if (change == InDropbox.Edited) user.Edit("/Parent/F/a", now); else if (change == InDropbox.Made) user.Create("/Parent/F/new", now);
            else if (change == InDropbox.Deleted) user.Delete("/Parent/F/a"); else user.Move("/Parent/F/a", "/Parent/F/new");
        };
        await Running(f, OneSidePolicy.KeepEverything, volume => volume, volume => volume.Head(), async (volume, sent, Until) =>
        {
            account.Stored = () => Until("the feed stored the change", async () => await f.db.Observed.RemoteCursorAsync(f.pair.Id, default) == f.cloud.HeadCursor(f.pair.RemoteRoot));
            using var ended = new CancellationTokenSource(); var pump = volume.RunAsync(ended.Token);
            // A file from Dropbox ends each turn; the second one shows that the turn of the first is over.
            await Until("the folder is scanned", () => Task.FromResult(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is not [{ Scanned: false }]));
            foreach (var name in new[] { "1", "2" }) { f.cloud.User.Create("/Parent/" + name, [3]); await Until(name + " is synced", () => Task.FromResult(f.Row(name)?.Base != null)); }
            foreach (var name in new[] { "F/a", "F/new" }) Check.Require(f.Row(name)?.Remote == await f.InDropbox(name), $"{name} is known as {f.Row(name)?.Remote}, and Dropbox has {await f.InDropbox(name)}; {string.Join(", ", sent)}");
            await Until("the change is on the PC", () => Task.FromResult(change == InDropbox.Deleted ? !File.Exists(f.At(path)) : f.Row(path) is { Base: not null } row && row.Base.RemoteHash == row.Remote?.Hash && File.ReadAllBytes(f.At(path)).SequenceEqual(now)));
            Check.Require(File.Exists(f.At("F/b")) && await f.InDropbox("F/b") != null && File.Exists(f.At("F/a")) == change is InDropbox.Edited or InDropbox.Made, "Another file went, or the old name came back: " + string.Join(", ", sent));
            if (change == InDropbox.Deleted) Check.Require(new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).SequenceEqual([SyncShark.Cases.Tests.Convergence.VersionLedger.Id([1])]), "The deleted file is not in the recovery folder");
            Check.Require(f.cloud.History.Any(v => v.Rev == old.Rev), "Dropbox lost the old version");
            Check.Require(!sent.Any(s => s.StartsWith("Upload", StringComparison.Ordinal) || s.StartsWith("DeleteRemote", StringComparison.Ordinal)), "Something was written to Dropbox: " + string.Join(", ", sent));
            ended.Cancel(); try { await pump; } catch (OperationCanceledException) when (ended.IsCancellationRequested) { }
        }, differs);
    }

    /// <summary>The account; something changes in it once a folder has been listed, and the feed is told before the listing ends.</summary>
    public class Overtaken : DispatchProxy
    {
        internal SyncShark.Cases.Tests.Fakes.FakeDropbox Cloud = null!;
        internal Action Changed = null!;
        /// <summary>Ends once the feed has stored the change.</summary>
        internal Func<Task> Stored = null!;
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> told = new(); // Without that option the feed goes on inside SetResult, up to its next wait.
        private volatile bool reads;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IRemoteReader.WaitForChangeAsync) && !told.Task.IsCompleted)
            {
                var ct = (CancellationToken)args![1]!; ct.Register(() => told.TrySetCanceled(ct)); waiting.TrySetResult();
                return told.Task;
            }
            if (method.Name == nameof(IRemoteReader.ContinueAsync) && told.Task.IsCompleted) reads = true;
            var result = method.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null);
            if (ReferenceEquals(result, Cloud)) return this; // Asked for the reader of one scan, the account names itself: the scan would then list past this check.
            return result is IAsyncEnumerable<RemotePage> listing && method.Name == nameof(IRemoteReader.ListAsync) ? Then(listing) : result;
        }
        private async IAsyncEnumerable<RemotePage> Then(IAsyncEnumerable<RemotePage> listing)
        {
            await foreach (var page in listing) yield return page;
            await waiting.Task.WaitAsync(Check.HangLimit);
            Changed(); told.TrySetResult(true);
            if (reads) await Stored(); // Otherwise the feed waits until the scan is stored.
        }
    }

    /// <summary>The PC's observer; something happens after the walk of the folder that syncs again has read everything.</summary>
    public class Passed : DispatchProxy
    {
        internal Core.LocalFeed.VolumeFeed Volume = null!;
        internal Func<Task> After = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var result = method!.Invoke(Volume, BindingFlags.DoNotWrapExceptions, null, args, null);
            return result is IAsyncEnumerable<WalkBatch> walk ? Followed(walk, () => After()) : result;
        }
    }

    /// <summary>A walk, and what happens once it has read everything.</summary>
    internal static async IAsyncEnumerable<WalkBatch> Followed(IAsyncEnumerable<WalkBatch> walk, Func<Task> after)
    {
        await foreach (var batch in walk) yield return batch;
        await after();
    }

    /// <summary>Runs the check with the pair's own loop, which starts at the saved positions and finds the folder F to be synced again. Opening runs once, after the turn has read its rules and before the scan of F opens.</summary>
    private static async Task Running(SyncedPair f, OneSidePolicy oneSide, Func<Core.LocalFeed.VolumeFeed, ILocalObserver> through, Func<Core.LocalFeed.VolumeFeed, JournalPosition> from,
        Func<Core.LocalFeed.VolumeFeed, IEnumerable<string>, Func<string, Func<Task<bool>>, Task>, Task> check, FirstRunPolicy differs = FirstRunPolicy.NewestWins, Action? opening = null,
        Core.LocalFeed.IVolumeJournal? journal = null, Action<PairLoop>? started = null)
    {
        await MovedIntoRangeCheck.SyncAgain(f, "F", oneSide, differs);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line =>
        {
            var parts = line.Split(LogLine.FieldSeparator);
            if (parts is ["Effect", var op, var path, ..]) sent.Enqueue(op + " " + path);
            // The loop's last word before it starts the scan.
            else if (parts is [LogLine.StageKind, nameof(PairLoop.RequestRepair), ..]) Interlocked.Exchange(ref opening, null)?.Invoke();
        });
        await using var volume = new Core.LocalFeed.VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, log, journal ?? new Core.LocalFeed.UsnJournal());
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], from(volume), default);
        using var stop = new CancellationTokenSource(); var go = new TaskCompletionSource();
        var loop = new PairLoop(f.db.Pairs.Find(f.pair.Id)!, f.db, through(volume), f.Files, async ct => { await go.Task.WaitAsync(ct); return (f.Reader ?? f.cloud, f.cloud); }, SettingsParser.Load(), log, TimeProvider.System);
        started?.Invoke(loop);
        var running = loop.RunAsync(stop.Token);
        Task Until(string what, Func<Task<bool>> done)
        {
            go.TrySetResult(); // The check is set up once it waits for something.
            return Check.Within(what, async ct =>
            {
                while (!await done()) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield(); }
            }, default, () => string.Join(", ", sent));
        }
        try { await check(volume, sent, Until); }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    /// <summary>The PC's observer with a change history that ends one entry later once something moved during the scan of a folder, and that is read when the check says so.</summary>
    public class Behind : DispatchProxy
    {
        internal Core.LocalFeed.VolumeFeed Volume = null!;
        internal Action? Moved;
        internal readonly JournalPosition At = new(1, 1);
        private readonly TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action? changed;
        private volatile bool moved;
        internal void CatchUp() { read.SetResult(); changed!(); }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(ILocalObserver.Head): return moved ? At with { NextUsn = At.NextUsn + 1 } : At;
                case nameof(ILocalObserver.CaughtUp): return read.Task.IsCompleted || (JournalPosition)args![1]! == At;
                case nameof(ILocalObserver.ReachedAsync): return (JournalPosition)args![1]! == At ? Task.CompletedTask : read.Task;
                case nameof(ILocalObserver.AttachAsync): changed = (Action)args![3]!; return Task.FromResult<Func<bool>>(() => false);
                case nameof(ILocalObserver.WalkAsync): Moved!(); moved = true; break;
            }
            return method.Invoke(Volume, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }
}
