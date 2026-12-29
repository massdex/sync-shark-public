using System.Collections.Concurrent;
using System.Reflection;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A pair with work waiting judges what is gone on the PC by an end of the change journal that no earlier turn has used. An end that is
/// still waited for stays, so nothing waits for ever on a busy drive. An untick takes nothing away while the reader has not come up to the end, or while a change of its folder is known to be on its way.</summary>
internal static class BusyPairEndCheck
{
    public static Task Run() => Check.All([..from folder in new[] { false, true } from late in new[] { false, true }
          select new Check($"{nameof(MovedTwice)}, out of a renamed folder {folder}, the reader comes up to the end late {late}", () => MovedTwice(folder, late)),
        ..from held in new[] { false, true } from scanned in new[] { false, true } where held || !scanned
          select new Check($"{nameof(LandsWhileListed)}, a deletion waits {held}, behind a scan {scanned}", () => LandsWhileListed(held, scanned)),
        ..from replaces in new[] { false, true } select new Check($"{nameof(HeldInTurn)}, Dropbox replaces a file in every turn {replaces}", () => HeldInTurn(replaces)), new(nameof(NeverQuiet), NeverQuiet),
        ..from side in Enum.GetValues<Side>() from noEnd in new[] { false, true } from other in new[] { (Runs: false, Again: false), (Runs: false, Again: true), (Runs: true, Again: false), (Runs: true, Again: true) }
          select new Check($"{nameof(Unticked)}, {side} loses its copy, the end cannot be read either {noEnd}, another removal runs {other.Runs}, the untick waited before {other.Again}", () => Unticked(side, noEnd, other.Runs, other.Again)),
        ..from side in Enum.GetValues<Side>() from storing in new[] { false, true } select new Check($"{nameof(OnItsWay)}, {side} loses its copy, the change is just being stored {storing}", () => OnItsWay(side, storing)), new(nameof(SavedIsTold), SavedIsTold)]);

    // An upload runs, planned by an end that the reader had come up to, or comes up to only while the upload runs. Meanwhile x becomes y, and y becomes z after the reader has asked where the item is and before it looks there.
    // Or a folder is renamed, and a file leaves it before the reader lists it. The change behind that page tells of the last move, and it is not read yet.
    private static async Task MovedTwice(bool folder, bool late)
    {
        await using var f = await SyncedPair.Synced(folder ? ["P/f", "P/g", "R/x"] : ["x", "kept"]);
        var (from, to) = folder ? ("P/f", "R/f") : ("x", "z");
        var id = (await f.InDropbox(from))!.Id;
        var behind = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? moveOn = null; JournalPosition? end = null; bool behindEnd = false, moved = false, held = false; var waits = 0;
        void Between() { if (Interlocked.Exchange(ref moveOn, null) is { } move) { move(); Volatile.Write(ref end, null); Volatile.Write(ref moved, true); } }
        var store = Told.Of<IObservedStore>(f.db.Observed, (name, args, real) =>
        {
            if (name == nameof(IObservedStore.PathsByLocalIdAsync) && Volatile.Read(ref held)) return Told.After<ILookup<long, string>>(behind.Task, real, (CancellationToken)args[2]!);
            if (folder && name == nameof(IObservedStore.OpenRepairAsync)) Between();
            if (name == nameof(IObservedStore.ApplyLocalAsync) && args[2] != null) Volatile.Write(ref held, Volatile.Read(ref moved)); // The page with the first move ends here.
            return real();
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, store, new RepairChecks.Log());
        var observer = Told.Of<ILocalObserver>(volume, (name, args, real) =>
        {
            if (name == nameof(ILocalObserver.CaughtUp) && Interlocked.Exchange(ref behindEnd, false)) return false;
            if (name == nameof(ILocalObserver.Head)) return Volatile.Read(ref end) ?? real();
            if (name == nameof(ILocalObserver.ReachedAsync)) Interlocked.Increment(ref waits);
            if (!folder && name == nameof(ILocalObserver.AttachAsync) && args[1] is Func<PathScope> scope) args[1] = () => { Between(); return scope(); }; // The first name of a page asks for the rules.
            return real();
        });
        var writer = OneTurnEndCheck.FirstUpload.Of(f.cloud, out var upload);
        await OneTurnEndCheck.Reading(volume, () => OneTurnEndCheck.Running(f, observer, end = volume.Head(), f.cloud, writer, async (loop, sent, until) =>
        {
            await until("the pair is idle", () => loop.Status.Phase == PairPhase.Idle);
            behindEnd = late; File.WriteAllBytes(f.At("one"), [2]);
            await until("the upload runs", () => upload.Entered.Task.IsCompleted);
            if (folder) { f.cloud.User.CreateFolder("/Parent/Q"); f.cloud.User.Create("/Parent/Q/there", [4]); await until("Dropbox's folder is stored", () => f.Row("Q/there")?.Remote != null); }
            var before = volume.Head(); await until("the reader has come up", () => volume.CaughtUp(f.pair.Id, before));
            moveOn = () => File.Move(f.At(folder ? "Q/f" : "y"), f.At(to));
            if (folder) Directory.Move(f.At("P"), f.At("Q")); else File.Move(f.At("x"), f.At("y"));
            await until("the first move is stored", () => Volatile.Read(ref held) && f.Row(from) is not { Local: not null });
            Check.Require(File.Exists(f.At(to)) && f.Row(to)?.Local == null, "Setup: the last move was not made, or was told already");
            upload.Release.SetResult();
            bool There() => f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Any(e => e.Facts?.Id == id);
            await until("the turn behind the upload is over", () => !There() || Volatile.Read(ref waits) != 0);
            Check.Require(There(), "A file that was moved on the PC was deleted in Dropbox: " + string.Join(", ", sent));
            behind.SetResult();
            await until("all is synced", () => volume.CaughtUp(f.pair.Id, volume.Head()) && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require((await f.InDropbox(to))?.Id == id && await f.InDropbox(from) == null, "The moved file lost its history in Dropbox: " + string.Join(", ", sent));
        }));
    }

    // One turn downloads P/new and uploads another file; with held, a folder deleted in Dropbox waits in it for the end of the page. P is unread meanwhile and is listed whole: the download
    // lands behind the listing and before that is stored, so the listing takes it for gone. The upload ends after the page. Only the page behind it tells of the file.
    private static async Task LandsWhileListed(bool held, bool scanned)
    {
        await using var f = await SyncedPair.Synced("P/x", "D/y", "S/z");
        var drive = Path.GetPathRoot(f.pair.LocalRoot)!; var journal = new OneTurnEndCheck.PagedJournal(drive); var start = journal.Now; var page = start;
        void Change() { File.SetAttributes(f.At("P"), File.GetAttributes(f.At("P")) ^ FileAttributes.NotContentIndexed); page = journal.Now; journal.Tell(page, start); }
        if (scanned) { journal.Tell(start, start); await MovedIntoRangeCheck.SyncAgain(f, "S", OneSidePolicy.KeepEverything); } else Change();
        var id = f.cloud.User.Create("/Parent/P/new", [5]).Id; if (held) f.cloud.User.Delete("/Parent/D"); await f.ObserveDropbox();
        File.WriteAllBytes(f.At("one"), [2]); await f.Observe(f.Seen("one"));
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        JournalPosition? waited = null; var taken = false;
        async Task<IRepairSession> Listing(Task<IRepairSession> opened)
        {
            var listing = await opened;
            return Told.Of(listing, (name, args, real) => name == nameof(IRepairSession.MergeAsync) ? Told.After<int>(Landed(), real, (CancellationToken)args[2]!) : real());
        }
        async Task Landed()
        {
            release.TrySetResult();
            await Check.Within("the download is recorded", async ct => { while (f.Row("P/new")?.Base == null) { ct.ThrowIfCancellationRequested(); await Task.Yield(); } });
        }
        var store = Told.Of<IObservedStore>(f.db.Observed, (name, args, real) =>
        {
            if (name == nameof(IObservedStore.ApplyLocalAsync) && args[2] != null && release.Task.IsCompleted) taken |= f.Row("P/new") is { Local: null, Base: not null };
            return name == nameof(IObservedStore.OpenRepairAsync) ? Listing((Task<IRepairSession>)real()!) : real();
        });
        await using var volume = new VolumeFeed(drive, store, new RepairChecks.Log(), journal);
        var observer = Asked(volume, end => Volatile.Write(ref waited, end), scanned ? Change : null);
        var reader = Told.Of<IRemoteReader>(f.cloud, (name, args, real) =>
        {
            if (name != nameof(IRemoteReader.DownloadAsync)) return real();
            entered.TrySetResult(); return Told.After<Stream>(release.Task, real, (CancellationToken)args[2]!);
        });
        var writer = OneTurnEndCheck.FirstUpload.Of(f.cloud, out var upload);
        await OneTurnEndCheck.Reading(volume, () => OneTurnEndCheck.Running(f, observer, start, reader, writer, async (loop, sent, until) =>
        {
            await until("the download and the upload run", () => entered.Task.IsCompleted && upload.Entered.Task.IsCompleted);
            await f.Observe(new LocalSeen("P", LocalFacts.Unread(true, listedId: f.Row("P")!.Local!.FileId)));
            journal.Tell(null, page); // From here the drive says where its journal ends.
            await until("the listing is stored", () => volume.CaughtUp(f.pair.Id, page));
            Check.Require(taken && File.Exists(f.At("P/new")), "Setup: the listing did not take the downloaded file for gone");
            upload.Release.SetResult();
            bool There() => f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Any(e => e.Facts?.Id == id);
            await until("the turn behind the listing is over", () => !There() || Volatile.Read(ref waited)?.NextUsn > page.NextUsn);
            Check.Require(There(), "A file that was just downloaded was deleted in Dropbox: " + string.Join(", ", sent));
            var last = journal.Now; journal.Tell(last, last);
            await until("all is synced", () => volume.CaughtUp(f.pair.Id, last) && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(There() && f.Row("P/new") is { Local: not null, Base: not null } && File.Exists(f.At("P/new")), "The downloaded file is not on both sides: " + string.Join(", ", sent));
        }));
    }

    // The drive is never quiet, and Dropbox reports something while each turn that has the PC side read is planned, but for the first turn after such a report. A deletion waits
    // for the one side and for the other in turn; it goes in that first turn, by the end that was read for it. So it does when Dropbox replaces a file in each of these turns.
    private static async Task HeldInTurn(bool replaces)
    {
        string[] files = replaces ? [.. Enumerable.Range(0, 8).Select(i => "file" + i)] : [];
        await using var f = await SyncedPair.Synced(["gone", "kept", .. files]);
        File.Delete(f.At("gone")); await f.Observe(new LocalSeen("gone", null));
        var first = f.db.NowMs; while (f.db.NowMs == first) await Task.Yield(); // The deletion is due before the files.
        foreach (var file in files) f.cloud.User.Edit("/Parent/" + file, [4, 5]);
        await f.ObserveDropbox();
        var writer = Told.Of<IRemoteWriter>(f.cloud, (name, _, real) => name == "get_" + nameof(IRemoteWriter.UploadBatchMaximum) ? 2 : real());
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, new RepairChecks.Log());
        ulong last = 1, read = 1; bool report = false, quiet = false; var reports = 0;
        TaskCompletionSource? asked = null, listed = null;
        var observer = Scripted(volume, () => ++last, end => { var caught = end <= read; (report, quiet) = (caught && !quiet, false); return caught; }, end =>
        {
            read = Math.Max(read, end);
            if (Interlocked.Exchange(ref listed, null) is { } page) { quiet = true; page.SetResult(); }
        });
        var account = Told.Of<IRemoteReader>(f.cloud, (name, args, real) =>
        {
            if (name == nameof(IRemoteReader.ContinueAsync) && Volatile.Read(ref listed) is { } page) { asked!.TrySetResult(); return Told.After<RemotePage>(page.Task, real, (CancellationToken)args[1]!); }
            if (name == "get_" + nameof(IRemoteReader.Clock) && report)
            {
                report = false; asked = new(TaskCreationOptions.RunContinuationsAsynchronously); Volatile.Write(ref listed, new(TaskCreationOptions.RunContinuationsAsynchronously));
                f.cloud.User.Create("/Parent/news" + Interlocked.Increment(ref reports), [6]);
                asked.Task.WaitAsync(Check.HangLimit).GetAwaiter().GetResult();
            }
            return real();
        });
        await OneTurnEndCheck.Running(f, observer, Start, account, writer, async (_, sent, until) =>
        {
            bool There() => f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Any(e => e.Path.EndsWith("/gone", StringComparison.Ordinal));
            await until("the file is deleted in Dropbox, or Dropbox reports again", () => !There() || Volatile.Read(ref reports) > 1);
            Check.Require(!There() && reports == 1, $"The deletion did not go in the first turn with both sides read, after {reports} reports: {string.Join(", ", sent)}");
            Check.Require(!replaces || !sent.Contains("Download " + files[^1]), "The deletion went only once Dropbox had replaced every file: " + string.Join(", ", sent));
        });
    }

    // Many uploads wait, one for each turn. The drive names a later end at every question, and the reader is always one question behind. A folder is ticked again, a deletion is in
    // the middle, and Sync again is pressed on an unread folder. The scans need no deletion that waits for the reader: they run before it is due, and it runs before the uploads are over.
    private static async Task NeverQuiet()
    {
        const int uploads = 20;
        await using var f = await SyncedPair.Synced("F/a", "G/b", "gone");
        await MovedIntoRangeCheck.SyncAgain(f, "F", OneSidePolicy.KeepEverything);
        await f.Observe(new LocalSeen("G", LocalFacts.Unread(true, listedId: f.Row("G")!.Local!.FileId)));
        File.Delete(f.At("gone"));
        foreach (var i in Enumerable.Range(0, uploads))
        {
            if (i == uploads / 2) await f.Observe(new LocalSeen("gone", null));
            File.WriteAllBytes(f.At("n" + i), [2]); await f.Observe(f.Seen("n" + i));
        }
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, new RepairChecks.Log());
        ulong last = 1, read = 1; var sentBefore = 0; var ran = new ConcurrentDictionary<string, int>();
        var observer = Scripted(volume, () => ++last, end => { var caught = end <= read; read = Math.Max(read, end); return caught; }, end => read = Math.Max(read, end),
            root => ran.TryAdd(root, Volatile.Read(ref sentBefore)));
        var first = OneTurnEndCheck.FirstUpload.Of(f.cloud, out var upload);
        var writer = Told.Of<IRemoteWriter>(first, (name, _, real) =>
        {
            if (name == "get_" + nameof(IRemoteWriter.UploadBatchMaximum)) return 1;
            if (name == nameof(IRemoteWriter.UploadAsync)) Interlocked.Increment(ref sentBefore);
            if (name == nameof(IRemoteWriter.DeleteAsync)) ran.TryAdd("gone", Volatile.Read(ref sentBefore));
            return real();
        });
        await OneTurnEndCheck.Running(f, observer, Start, f.cloud, writer, async (loop, sent, until) =>
        {
            await until("the first upload runs", () => upload.Entered.Task.IsCompleted);
            loop.Retry([f.Row("G")!]);
            upload.Release.SetResult();
            await until("all is synced", () => f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0 && RepairChecks.Quiet(loop, f.db, f.pair, default));
            foreach (var (step, before) in new[] { ("F", uploads / 2), ("G", uploads / 2), ("gone", uploads) })
                Check.Require(ran.TryGetValue(step, out var at) && at < before, $"{step} did not get its turn between the uploads: {string.Join(", ", ran)}; {string.Join(", ", sent)}");
            Check.Require(await f.InDropbox("gone") == null && await f.InDropbox("F/a") != null && await f.InDropbox("G/b") != null, "Not exactly the deleted file went: " + string.Join(", ", sent));
        });
    }

    // The reader fails, and with it perhaps the question for the end. A file is edited on the PC, and its folder is unticked for one side, while the pair is idle
    // or while the removal of another folder runs. Or the same untick waited already, behind that removal or while Dropbox was asked whether it is caught up, and is taken back before the edit. The edit goes to Dropbox before anything of its folder goes.
    private static async Task Unticked(Side side, bool noEnd, bool busy, bool again)
    {
        await using var f = await SyncedPair.Synced("A/a", "P/f", "P/g", "kept");
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        bool fails = false; int failures = 0, waits = 0;
        var store = Told.Of<IObservedStore>(f.db.Observed, (name, _, real) =>
        {
            if (name != nameof(IObservedStore.PathsByLocalIdAsync) || !Volatile.Read(ref fails)) return real();
            Interlocked.Increment(ref failures); throw new IOException("The page was not read");
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, store, new RepairChecks.Log());
        var observer = Told.Of<ILocalObserver>(volume, (name, _, real) =>
        {
            if (name == nameof(ILocalObserver.ReachedAsync)) Interlocked.Increment(ref waits);
            return noEnd && name == nameof(ILocalObserver.Head) && Volatile.Read(ref fails) ? throw new IOException("The end was not read") : real();
        });
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Told.Of<IRemoteWriter>(f.cloud, (name, args, real) => name == nameof(IRemoteWriter.DeleteAsync) && entered.TrySetResult()
            ? Told.After<IReadOnlyList<WriteResult>>(release.Task, real, (CancellationToken)args[1]!) : real());
        var reader = Told.Of<IRemoteReader>(f.cloud, (name, args, real) => name == nameof(IRemoteReader.ContinueAsync) && args[2] is false && !busy && entered.TrySetResult()
            ? Told.After<RemotePage>(release.Task, real, (CancellationToken)args[1]!) : real());
        await OneTurnEndCheck.Reading(volume, () => OneTurnEndCheck.Running(f, observer, volume.Head(), reader, writer, async (loop, sent, until) =>
        {
            await until("the pair is idle", () => loop.Status.Phase == PairPhase.Idle);
            Task Save(Func<IReadOnlyList<PendingRemoval>, IEnumerable<PendingRemoval>> edit) => SaveRules(f, r => r with { Removals = [.. edit(r.Removals)] }, rules => loop.RulesSaved(rules));
            PendingRemoval other = new("A", Side.Remote), untick = new("P", side);
            if (busy) { await Save(r => again ? [.. r, other, untick] : [.. r, other]); await until("the other removal runs", () => entered.Task.IsCompleted); }
            else if (again) { await Save(r => [.. r, untick]); await until("Dropbox is asked for the untick", () => entered.Task.IsCompleted); }
            else entered.SetResult();
            if (again) await Save(r => r.Where(waiting => waiting != untick));
            Volatile.Write(ref fails, true); File.WriteAllBytes(f.At("P/f"), [4, 5, 6, 7]);
            await until("the reader fails", () => volume.Stalled);
            var waited = Volatile.Read(ref waits);
            await Save(r => [.. r, untick]);
            release.SetResult();
            bool Started() => !f.db.Pairs.Find(f.pair.Id)!.Rules.Removals.Contains(untick);
            IEnumerable<string> OfFolder() => sent.Where(s => s.Contains(" P", StringComparison.Ordinal));
            await until("the loop waits for the PC side", () => Started() || (noEnd ? loop.Activity?.WaitReason != null : Volatile.Read(ref waits) > waited));
            if (!noEnd && !Started())
            {
                // Each failure ends the wait once: the loop does not go round without rest, and it does not sleep through a failure.
                var (from, failed) = (Volatile.Read(ref waits), Volatile.Read(ref failures));
                await until("the loop waits again after more failures", () => { volume.TryNow(); return Started() || Volatile.Read(ref failures) >= failed + 5 && Volatile.Read(ref waits) > from; });
                var (again, more) = (Volatile.Read(ref waits) - from, Volatile.Read(ref failures) - failed); // The failures are read last, so none that ended a wait is left out.
                Check.Require(again <= more + 1, $"The loop waited {again} times while the reader failed {more} times");
            }
            Check.Require(!Started() && !OfFolder().Any(), "The removal started before the edit was read: " + string.Join(", ", sent));
            Volatile.Write(ref fails, false);
            await until("the untick is over", () => f.db.Pairs.Find(f.pair.Id)!.Rules is { Exclusions.Count: > 0, Removals.Count: 0 } && Started() && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(OfFolder().FirstOrDefault() == "Upload P/f", "The edit did not go to Dropbox first: " + string.Join(", ", sent));
            var cloud = await f.InDropbox("P/f");
            Check.Require(side == Side.Local ? cloud?.Size == 4 && !Directory.Exists(f.At("P")) : cloud == null && File.ReadAllBytes(f.At("P/f")).Length == 4 && File.Exists(f.At("P/g")),
                "The edit is not on the side that keeps the folder, or the other copy stayed: " + string.Join(", ", sent));
        }));
    }

    // A file of an unticked folder was changed in Dropbox, and the feed has not brought it yet. Dropbox names it when it is asked for the untick; or it cannot be asked, and the change is just
    // being stored while the loop goes from that question to the start. The change comes to the PC before anything of the folder goes, and the loop rests until it is brought.
    private static async Task OnItsWay(Side side, bool storing)
    {
        await using var f = await SyncedPair.Synced("P/f", "P/g", "kept");
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, new RepairChecks.Log());
        var brought = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var asked = 0;
        var answer = new TaskCompletionSource<RemotePage>(); // The loop goes on inside the call that answers it, as far as the store that is held.
        var reader = Told.Of<IRemoteReader>(f.cloud, (name, args, real) => name switch
        {
            nameof(IRemoteReader.WaitForChangeAsync) => Told.After<bool>(brought.Task, real, (CancellationToken)args[1]!),
            nameof(IRemoteReader.ContinueAsync) when args[2] is false && Interlocked.Increment(ref asked) == 1 && storing => answer.Task,
            _ => real(),
        });
        await OneTurnEndCheck.Running(f, OneTurnEndCheck.ReadToTheEnd.Of(volume), OneTurnEndCheck.ReadToTheEnd.Start, reader, f.cloud, async (loop, sent, until) =>
        {
            await until("the pair is idle", () => loop.Status.Phase == PairPhase.Idle);
            var edited = f.cloud.User.Edit("/Parent/P/f", [4, 5, 6, 7]);
            var untick = new PendingRemoval("P", side);
            bool Started() => !f.db.Pairs.Find(f.pair.Id)!.Rules.Removals.Contains(untick);
            await SaveRules(f, r => r with { Removals = [untick] }, rules => loop.RulesSaved(rules));
            await until("Dropbox is asked for the untick", () => Volatile.Read(ref asked) != 0);
            if (storing)
            {
                using ManualResetEventSlim held = new(), release = new();
                var page = Told.Of<IReadOnlyList<RemoteSeen>>(new RemoteSeen[] { new("P/f", edited) }, (_, _, real) => { held.Set(); Check.Require(release.Wait(Check.HangLimit), "Setup: the page was not let go"); return real(); });
                var stored = Task.Run(() => f.db.Observed.ApplyRemoteAsync(f.pair.Id, page, null, default));
                Check.Require(held.Wait(Check.HangLimit), "Setup: the page is not being stored");
                answer.SetException(new HttpRequestException("Dropbox cannot be reached"));
                release.Set(); await stored; loop.Signal(); // As the feed does.
            }
            else
            {
                foreach (var _ in Enumerable.Range(0, 50)) DueBatch.Read(f.db, f.pair.Id, f.db.NowMs, 1, default); // As long as many turns.
                var before = Volatile.Read(ref asked);
                Check.Require(before <= 2, $"The loop asked Dropbox {before} times after one Save");
                loop.Signal(); await until("the loop has judged the answer", () => Started() || Volatile.Read(ref asked) > before);
                Check.Require(!Started(), "The removal started although Dropbox has a change of the folder: " + string.Join(", ", sent));
            }
            brought.SetResult();
            await until("the untick is over", () => f.db.Pairs.Find(f.pair.Id)!.Rules is { Exclusions.Count: > 0, Removals.Count: 0 } && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(sent.FirstOrDefault(s => s.Contains(" P", StringComparison.Ordinal)) == "Download P/f", "The change did not come to the PC first: " + string.Join(", ", sent));
            var cloud = await f.InDropbox("P/f");
            Check.Require(side == Side.Local ? cloud?.Rev == edited.Rev && !Directory.Exists(f.At("P")) : cloud == null && File.ReadAllBytes(f.At("P/f")).Length == 4 && File.Exists(f.At("P/g")),
                "The change is not on the side that keeps the folder, or the other copy stayed: " + string.Join(", ", sent));
        });
    }

    // The store tells the loop of saved rules before it lets go of its gate, which the read of a turn's batch takes: a turn that sees an untick also sees that rules were saved.
    // A write takes the same gate. Were that free, the write would be over when its call returns.
    private static async Task SavedIsTold()
    {
        await using var f = await SyncedPair.Synced("P/f");
        Task<PairRules>? next = null; var held = false;
        await SaveRules(f, r => r with { Removals = [new("P", Side.Local)] }, _ => { next = SaveRules(f, r => r, _ => { }); held = !next.IsCompleted; });
        Check.Require(held && (await next!).Removals.Count != 0, "The next one at the store could see saved rules before the loop was told of them");
    }

    internal static Task<PairRules> SaveRules(SyncedPair f, Func<PairRules, PairRules> edit, Action<PairRules> publish) =>
        f.db.Pairs.SaveRulesAsync<PairRules>(f.pair.Id, null, (pair, _, _) => { var rules = edit(pair.Rules); return (rules, [], rules); }, default, publish);

    internal static readonly JournalPosition Start = new(1, 1);

    // The PC's observer, which tells the check of each end that the loop waits for. The second question for the end finds the change made.
    internal static ILocalObserver Asked(VolumeFeed volume, Action<JournalPosition> waited, Action? change)
    {
        var ends = 0;
        return Told.Of<ILocalObserver>(volume, (name, args, real) =>
        {
            if (name == nameof(ILocalObserver.ReachedAsync)) waited((JournalPosition)args[1]!);
            if (name == nameof(ILocalObserver.Head) && Interlocked.Increment(ref ends) == 2) change?.Invoke(); // The scan asks here: its end lies behind what the reader has read, and the reader goes on from there.
            return real();
        });
    }

    // The PC's observer, whose changes the check stores itself. The check says where the journal ends and how far it is read.
    internal static ILocalObserver Scripted(VolumeFeed volume, Func<ulong> last, Func<ulong, bool> caughtUp, Action<ulong> waited, Action<string>? walked = null) =>
        Told.Of<ILocalObserver>(volume, (name, args, real) =>
        {
            switch (name)
            {
                case nameof(ILocalObserver.Head): return Start with { NextUsn = last() };
                case nameof(ILocalObserver.CaughtUp): return caughtUp(((JournalPosition)args[1]!).NextUsn);
                case nameof(ILocalObserver.ReachedAsync): waited(((JournalPosition)args[1]!).NextUsn); return Task.CompletedTask;
                case nameof(ILocalObserver.AttachAsync): return Task.FromResult<Func<bool>>(() => false);
                case nameof(ILocalObserver.Detach): return null;
                case nameof(ILocalObserver.WalkAsync): walked?.Invoke(((LocalSeen)args[2]!).Path); break;
            }
            return real();
        });

    /// <summary>Any part of the engine; the check answers its calls, or passes them on to the real one.</summary>
    public class Told : DispatchProxy
    {
        private object behind = null!;
        private Func<string, object?[], Func<object?>, object?> answer = null!;
        internal static T Of<T>(T real, Func<string, object?[], Func<object?>, object?> answer) where T : class
        {
            var told = Create<T, Told>(); (((Told)(object)told).behind, ((Told)(object)told).answer) = (real, answer);
            return told;
        }
        internal static async Task<T> After<T>(Task first, Func<object?> real, CancellationToken ct) { await first.WaitAsync(ct); return await (Task<T>)real()!; }
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            answer(method!.Name, args ?? [], () => method.Invoke(behind, BindingFlags.DoNotWrapExceptions, null, args, null));
    }
}
