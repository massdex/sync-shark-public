using System.Collections.Concurrent;
using System.Reflection;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A pair with work waiting judges what is gone on the PC by an end of the change journal that no earlier turn has used. An end that is
/// still waited for stays, so nothing waits for ever on a busy drive.</summary>
internal static class BusyPairEndCheck
{
    public static Task Run() => Check.All([..from folder in new[] { false, true } select new Check($"{nameof(MovedTwice)}, out of a renamed folder {folder}", () => MovedTwice(folder)),
        new(nameof(HeldInTurn), HeldInTurn), new(nameof(NeverQuiet), NeverQuiet)]);

    // An upload runs, planned by an end that the reader had come up to. Meanwhile x becomes y, and y becomes z after the reader has asked where the item is and before it looks there.
    // Or a folder is renamed, and a file leaves it before the reader lists it. The change behind that page tells of the last move, and it is not read yet.
    private static async Task MovedTwice(bool folder)
    {
        await using var f = await SyncedPair.Synced(folder ? ["P/f", "P/g", "R/x"] : ["x", "kept"]);
        var (from, to) = folder ? ("P/f", "R/f") : ("x", "z");
        var id = (await f.InDropbox(from))!.Id;
        var behind = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? moveOn = null; JournalPosition? end = null; bool moved = false, held = false; var waits = 0;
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
            if (name == nameof(ILocalObserver.Head)) return Volatile.Read(ref end) ?? real();
            if (name == nameof(ILocalObserver.ReachedAsync)) Interlocked.Increment(ref waits);
            if (!folder && name == nameof(ILocalObserver.AttachAsync) && args[1] is Func<PathScope> scope) args[1] = () => { Between(); return scope(); }; // The first name of a page asks for the rules.
            return real();
        });
        var writer = DispatchProxy.Create<IRemoteWriter, OneTurnEndCheck.FirstUpload>(); var upload = (OneTurnEndCheck.FirstUpload)(object)writer; upload.Cloud = f.cloud;
        using var ended = new CancellationTokenSource(); var pump = volume.RunAsync(ended.Token);
        try
        {
            await OneTurnEndCheck.Running(f, observer, end = volume.Head(), f.cloud, writer, async (loop, sent, until) =>
            {
                await until("the pair is idle", () => loop.Status.Phase == PairPhase.Idle);
                File.WriteAllBytes(f.At("one"), [2]);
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
            });
        }
        finally { await RepairChecks.Stopped(pump, ended); }
    }

    // The drive is never quiet, and Dropbox reports something while each turn that has the PC side read is planned, but for the first turn after such a report. A deletion waits
    // for the one side and for the other in turn; it goes in that first turn, by the end that was read for it.
    private static async Task HeldInTurn()
    {
        await using var f = await SyncedPair.Synced("gone", "kept");
        File.Delete(f.At("gone")); await f.Observe(new LocalSeen("gone", null));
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
        await OneTurnEndCheck.Running(f, observer, Start, account, f.cloud, async (_, sent, until) =>
        {
            bool There() => f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Any(e => e.Path.EndsWith("/gone", StringComparison.Ordinal));
            await until("the file is deleted in Dropbox, or Dropbox reports again", () => !There() || Volatile.Read(ref reports) > 1);
            Check.Require(!There() && reports == 1, $"The deletion did not go in the first turn with both sides read, after {reports} reports: {string.Join(", ", sent)}");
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
        var first = DispatchProxy.Create<IRemoteWriter, OneTurnEndCheck.FirstUpload>(); var upload = (OneTurnEndCheck.FirstUpload)(object)first; upload.Cloud = f.cloud;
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

    private static readonly JournalPosition Start = new(1, 1);

    // The PC's observer, whose changes the check stores itself. The check says where the journal ends and how far it is read.
    private static ILocalObserver Scripted(VolumeFeed volume, Func<ulong> last, Func<ulong, bool> caughtUp, Action<ulong> waited, Action<string>? walked = null) =>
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
