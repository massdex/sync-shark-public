using System.Reflection;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A new end of the change journal is asked for only once Dropbox has sent all its pages. A deletion that was planned
/// behind a long upload does not go when the item is back.</summary>
internal static class OneTurnEndCheck
{
    internal static Check[] Checks => [new(nameof(PulledOut), PulledOut),
        ..from synced in new[] { true, false } from folder in new[] { false, true } select new Check($"{nameof(PutBack)}, synced {synced}, folder {folder}", () => PutBack(synced, folder)),
        ..from synced in new[] { true, false } from folder in new[] { false, true } from other in new bool?[] { null, true, false }
          select new Check($"{nameof(StillGoes)}, synced {synced}, folder {folder}, the other kind {(other switch { null => "never", true => "before", _ => "meanwhile" })}", () => StillGoes(synced, folder, other)),
        ..from back in new[] { false, true } select new Check($"{nameof(Unticked)}, put back {back}", () => Unticked(back)),
        new(nameof(OneFilePutBack), OneFilePutBack), new(nameof(Store.StoreMoveChecks.PutBackIsAnswered), Store.StoreMoveChecks.PutBackIsAnswered)];

    // Dropbox has sent a page and not yet its last one. Meanwhile a folder is renamed and a file is pulled out of it; the reader has told of the rename, and not yet of the file.
    // Dropbox has a folder of the new name, so the folder goes there item by item. A folder that moves as one ends the session, and the next one asks for the end anew.
    private static async Task PulledOut()
    {
        await using var f = await SyncedPair.Synced("P/f", "P/g", "R/x", "gone");
        var (pulled, stayed) = ((await f.InDropbox("P/f"))!.Id, (await f.InDropbox("P/g"))!.Id);
        var journal = new PagedJournal(Path.GetPathRoot(f.pair.LocalRoot)!); var start = journal.Now; journal.Tell(start, start);
        var reader = DispatchProxy.Create<IRemoteReader, MorePages>(); var account = (MorePages)(object)reader; account.Cloud = f.cloud;
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, new RepairChecks.Log(), journal);
        var observer = DispatchProxy.Create<ILocalObserver, WaitedFor>(); var waited = (WaitedFor)(object)observer; waited.Volume = volume;
        await Reading(volume, () => Running(f, observer, start, reader, f.cloud, async (loop, sent, until) =>
        {
            await until("the pair is idle", () => loop.Status.Phase == PairPhase.Idle);
            account.MoreFollows = true;
            f.cloud.User.CreateFolder("/Parent/Q"); f.cloud.User.Create("/Parent/Q/there", [4]);
            await until("the first page is stored", () => account.Asked.Task.IsCompleted);
            File.WriteAllBytes(f.At("two"), [3]); File.Delete(f.At("gone")); Directory.Move(f.At("P"), f.At("Q")); var page = journal.Now;
            File.Move(f.At("Q/f"), f.At("R/f")); var last = journal.Now;
            journal.Tell(last, page);
            await until("the rename is stored", () => volume.CaughtUp(f.pair.Id, page));
            account.Release.SetResult();
            await until("the turn behind them is over", () => f.Row("two")?.Base != null && (loop.Status.Phase == PairPhase.Idle || waited.End == last));
            Check.Require(f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Any(e => e.Facts?.Id == pulled), "A file that was moved on the PC was deleted in Dropbox: " + string.Join(", ", sent));
            journal.Tell(last, last);
            await until("all is synced", () => volume.CaughtUp(f.pair.Id, last) && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require((await f.InDropbox("R/f"))?.Id == pulled && (await f.InDropbox("Q/g"))?.Id == stayed && await f.InDropbox("P") == null, "The moved items lost their history in Dropbox: " + string.Join(", ", sent));
            Check.Require(File.Exists(f.At("Q/there")), "The file of the folder in Dropbox did not come: " + string.Join(", ", sent));
            Check.Require(await f.InDropbox("gone") == null, "The deleted file stayed in Dropbox: " + string.Join(", ", sent));
        }));
    }

    // An item is gone on the PC, or a first sync that matches the PC exactly found it in Dropbox only. Its deletion is planned behind an upload, and the item comes back under its name before that ends.
    private static async Task PutBack(bool synced, bool folder)
    {
        await using var f = await Missing(synced, folder);
        string[] items = folder && synced ? ["gone", "gone/a"] : ["gone"];
        var before = await Task.WhenAll(items.Select(f.InDropbox));
        await DuringUpload(f, async () =>
        {
            if (synced) Directory.Move(f.pc.At("aside"), f.At("gone")); // Files too.
            else if (folder) Directory.CreateDirectory(f.At("gone"));
            else File.WriteAllBytes(f.At("gone"), [1]);
            await f.Observe([.. items.Select(f.Seen)]);
        }, async sent =>
        {
            foreach (var (item, last) in items.Zip(before)) Check.Require((await f.InDropbox(item))?.Id == last!.Id, $"{item} was put back on the PC and lost its history in Dropbox: {string.Join(", ", sent)}");
            Check.Require(folder ? Directory.Exists(f.At("gone")) : File.Exists(f.At("gone")), "The item did not stay on the PC: " + string.Join(", ", sent));
            await NothingOpen(f, items);
        });
    }

    // Only one file of a deleted folder is back, and the folder itself is not seen yet: that file keeps its history, the other one goes.
    private static async Task OneFilePutBack()
    {
        await using var f = await SyncedPair.Synced("gone/a", "gone/b");
        var back = (await f.InDropbox("gone/a"))!.Id;
        Directory.Move(f.At("gone"), f.pc.At("aside")); await f.Observe(new LocalSeen("gone", null));
        await DuringUpload(f, async () =>
        {
            Directory.CreateDirectory(f.At("gone")); File.Move(Path.Combine(f.pc.At("aside"), "a"), f.At("gone/a")); await f.Observe(f.Seen("gone/a"));
        }, async sent =>
        {
            Check.Require((await f.InDropbox("gone/a"))?.Id == back && await f.InDropbox("gone/b") == null, "Not exactly the file that stayed away went: " + string.Join(", ", sent));
            await NothingOpen(f, "gone/a");
        });
    }

    // An idle loop may still have a later try before it; an item that came back needs none.
    private static async Task NothingOpen(SyncedPair f, params string[] items)
    {
        var open = await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).Where(d => items.Any(item => PathNames.Key(item) == d.Key)).ToArrayAsync();
        Check.Require(open.Length == 0, "What was put back is still to be synced: " + string.Join(", ", open.Select(d => $"{d.Key} at {d.NextTryMs}, now {f.db.NowMs}")));
    }

    // The same deletions when the item stays away, or when an item of the other kind has its name, before the turn is planned or during the upload.
    private static async Task StillGoes(bool synced, bool folder, bool? otherBefore)
    {
        await using var f = await Missing(synced, folder);
        var last = (await f.InDropbox("gone"))!.Id;
        async Task Other()
        {
            if (folder) File.WriteAllBytes(f.At("gone"), [7, 8]); else Directory.CreateDirectory(f.At("gone"));
            await f.Observe(f.Seen("gone"));
        }
        if (otherBefore == true) await Other();
        await DuringUpload(f, () => otherBefore == false ? Other() : Task.CompletedTask, async sent =>
        {
            var now = await f.InDropbox("gone");
            Check.Require(otherBefore == null ? now == null : now != null && now.Id != last && now.IsFolder != folder, $"The deletion did not go, Dropbox has {now}: {string.Join(", ", sent)}");
        });
    }

    // A folder is unticked for Dropbox during the upload; its deletion was planned and it is back, or it was there all the time. It goes in Dropbox and stays on the PC.
    private static async Task Unticked(bool back)
    {
        await using var f = await SyncedPair.Synced("gone/a");
        if (back) { Directory.Move(f.At("gone"), f.pc.At("aside")); await f.Observe(new LocalSeen("gone", null)); }
        await DuringUpload(f, async () =>
        {
            if (back) { Directory.Move(f.pc.At("aside"), f.At("gone")); await f.Observe(f.Seen("gone"), f.Seen("gone/a")); }
            await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Removals = [new("gone", Side.Remote)] }, default);
        }, async sent => Check.Require(await f.InDropbox("gone") == null && File.Exists(f.At("gone/a")), "The unticked folder did not go in Dropbox, or not only there: " + string.Join(", ", sent)));
    }

    // "gone" is in Dropbox and not on the PC. What was synced lies beside the pair's folder; the rest is for a first sync in which the PC wins and is matched exactly.
    private static async Task<SyncedPair> Missing(bool synced, bool folder)
    {
        var f = await SyncedPair.Synced(!synced ? ["kept"] : folder ? ["kept", "gone/a"] : ["kept", "gone"]);
        if (synced) { Directory.Move(f.At("gone"), f.pc.At("aside")); await f.Observe(new LocalSeen("gone", null)); return f; }
        if (folder) f.cloud.User.CreateFolder("/Parent/gone"); else f.cloud.User.Create("/Parent/gone", [1]);
        await f.ObserveDropbox(); await f.Range(FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly);
        return f;
    }

    // The pair's first turn uploads a new file, and its deletions come after that. The upload ends once this has happened meanwhile.
    private static async Task DuringUpload(SyncedPair f, Func<Task> meanwhile, Func<IEnumerable<string>, Task> check)
    {
        var writer = FirstUpload.Of(f.cloud, out var upload);
        File.WriteAllBytes(f.At("one"), [2]); await f.Observe(f.Seen("one"));
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, new RepairChecks.Log());
        await Running(f, ReadToTheEnd.Of(volume), ReadToTheEnd.Start, f.cloud, writer, async (loop, sent, until) =>
        {
            await until("the upload runs", () => upload.Entered.Task.IsCompleted);
            await meanwhile();
            upload.Release.SetResult();
            await until("all is synced", () => f.Row("one")?.Base != null && f.db.Pairs.Find(f.pair.Id)!.Rules.Removals.Count == 0 && RepairChecks.Quiet(loop, f.db, f.pair, default));
            await check(sent);
        });
    }

    // The pair's own loop, from this position of the PC and from what Dropbox holds now.
    internal static async Task Running(SyncedPair f, ILocalObserver observer, JournalPosition start, IRemoteReader reader, IRemoteWriter writer,
        Func<PairLoop, IEnumerable<string>, Func<string, Func<bool>, Task>, Task> check, Action<string>? told = null)
    {
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], start, default);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => { told?.Invoke(line); if (line.Split(LogLine.FieldSeparator) is ["Effect", var op, var path, ..]) sent.Enqueue(op + " " + path); });
        var loop = new PairLoop(f.db.Pairs.Find(f.pair.Id)!, f.db, observer, f.Files, _ => new((reader, writer)), SettingsParser.Load(), log, TimeProvider.System);
        using var stop = new CancellationTokenSource(); var running = loop.RunAsync(stop.Token);
        try
        {
            await check(loop, sent, (what, done) => Check.Within(what, async ct =>
            {
                while (!done()) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield(); }
            }, default, () => $"{string.Join(", ", sent)}; {loop.Status.Phase}, {loop.Activity}"));
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    // The reader of the PC's change journal runs meanwhile.
    internal static async Task Reading(VolumeFeed volume, Func<Task> check)
    {
        using var ended = new CancellationTokenSource(); var pump = volume.RunAsync(ended.Token);
        try { await check(); }
        finally { await RepairChecks.Stopped(pump, ended); }
    }

    /// <summary>The real change journal of the drive; the check says where it ends, or leaves that to the drive, and how far its pages can be read.</summary>
    internal sealed class PagedJournal(string drive) : IVolumeJournal
    {
        private readonly UsnJournal real = new();
        private readonly Lock told = new();
        private JournalPosition? end;
        private JournalPosition readable = null!;
        private TaskCompletionSource more = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal JournalPosition Now => real.Retained(drive).Tail;
        internal void Tell(JournalPosition? last, JournalPosition page)
        {
            lock (told) { (end, readable) = (last, page); more.TrySetResult(); more = new(TaskCreationOptions.RunContinuationsAsynchronously); }
        }
        public (ulong First, JournalPosition Tail) Retained(string root) { lock (told) { var (first, tail) = real.Retained(root); return (first, end ?? tail); } }
        public async Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? to, int bytes, CancellationToken ct)
        {
            while (true)
            {
                Task next; JournalPosition page;
                lock (told) (next, page) = (more.Task, readable);
                if (from.NextUsn < page.NextUsn) return await real.ReadAsync(root, from, page, bytes, ct);
                await next.WaitAsync(ct);
            }
        }
    }

    /// <summary>The PC's observer; it knows which end the loop waited for last.</summary>
    public class WaitedFor : DispatchProxy
    {
        internal VolumeFeed Volume = null!;
        internal volatile JournalPosition? End;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(ILocalObserver.ReachedAsync)) End = (JournalPosition)args![1]!;
            return method.Invoke(Volume, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }

    /// <summary>The account; its first upload waits until the check lets it go.</summary>
    public class FirstUpload : DispatchProxy
    {
        internal SyncShark.Cases.Tests.Fakes.FakeDropbox Cloud = null!;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal static IRemoteWriter Of(SyncShark.Cases.Tests.Fakes.FakeDropbox cloud, out FirstUpload upload)
        {
            var writer = Create<IRemoteWriter, FirstUpload>(); upload = (FirstUpload)(object)writer; upload.Cloud = cloud;
            return writer;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == nameof(IRemoteWriter.UploadAsync) ? Upload((IReadOnlyList<UploadItem>)args![0]!, (CancellationToken)args[1]!) : method.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null);
        private async Task<IReadOnlyList<WriteResult>> Upload(IReadOnlyList<UploadItem> items, CancellationToken ct)
        {
            Entered.TrySetResult(); await Release.Task.WaitAsync(ct);
            return await Cloud.UploadAsync(items, ct);
        }
    }

    /// <summary>The account. Its feed says of one page that more follow; the page after that waits until the check gives it.</summary>
    public class MorePages : DispatchProxy
    {
        internal SyncShark.Cases.Tests.Fakes.FakeDropbox Cloud = null!;
        internal volatile bool MoreFollows;
        internal readonly TaskCompletionSource Asked = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool given;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IRemoteReader.ForObserver) => this,
            nameof(IRemoteReader.ContinueAsync) when given || MoreFollows => Continue((string)args![0]!, (CancellationToken)args[1]!),
            _ => method.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null),
        };
        private async Task<RemotePage> Continue(string cursor, CancellationToken ct)
        {
            if (MoreFollows) { MoreFollows = false; given = true; return await Cloud.ContinueAsync(cursor, ct) with { HasMore = true }; }
            Asked.TrySetResult(); await Release.Task.WaitAsync(ct);
            return await Cloud.ContinueAsync(cursor, ct);
        }
    }

    /// <summary>The PC's observer, whose changes the check stores itself: all of them have been read.</summary>
    public class ReadToTheEnd : DispatchProxy
    {
        internal static readonly JournalPosition Start = new(1, 1);
        private VolumeFeed volume = null!;
        internal static ILocalObserver Of(VolumeFeed volume)
        {
            var observer = Create<ILocalObserver, ReadToTheEnd>(); ((ReadToTheEnd)(object)observer).volume = volume;
            return observer;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(ILocalObserver.Head) => Start,
            nameof(ILocalObserver.CaughtUp) => true,
            nameof(ILocalObserver.ReachedAsync) => Task.CompletedTask,
            nameof(ILocalObserver.AttachAsync) => Task.FromResult<Func<bool>>(() => false),
            nameof(ILocalObserver.Detach) => null,
            _ => method.Invoke(volume, BindingFlags.DoNotWrapExceptions, null, args, null),
        };
    }
}
