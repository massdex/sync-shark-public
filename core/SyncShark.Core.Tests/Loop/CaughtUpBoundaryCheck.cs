using System.Collections;
using System.Threading.Channels;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A Save's caught-up check against a scripted PC journal on a busy volume: the journal end keeps moving, and the reader
/// reads only as far as each step allows. The check passes once the reader has passed the end as it stood when the check began, even
/// while the end moves on and an earlier position is already waited on; it misses when a journal pass fails or the pair stops being
/// observed first, and a check that begins while the reader backs off or after it stopped misses at once.</summary>
internal static class CaughtUpBoundaryCheck
{
    // Retained reports the current end; each read returns a page of unrelated activity up to the next allowed position, or fails at a
    // null step, as a full disk or an unreadable journal does, without advancing or detaching.
    private sealed class ScriptedJournal(ulong id) : IVolumeJournal
    {
        internal ulong End;
        internal readonly Channel<ulong?> Steps = Channel.CreateUnbounded<ulong?>();
        public (ulong, JournalPosition) Retained(string root) => (0, new(id, Volatile.Read(ref End)));
        public async Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct) =>
            await Steps.Reader.ReadAsync(ct) is { } step ? new(NtfsUsnPageStatus.Complete, step, null, []) : throw new InsufficientSpaceException(new IOException());
    }

    // Folders that nothing of Dropbox touches; it counts how many of them are looked at.
    private sealed class Folders(int count) : IReadOnlyList<string>
    {
        internal int Looks;
        public int Count => count;
        public string this[int index]
        {
            get
            {
                Looks++;
                return "D" + index;
            }
        }
        public IEnumerator<string> GetEnumerator() => Enumerable.Range(0, count).Select(i => this[i]).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static async Task Run()
    {
        using var deadline = new CancellationTokenSource(Check.HangLimit); var ct = deadline.Token;
        using var pc = new Convergence.PcUser(); var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(TimeProvider.System); var pair = await RepairChecks.Bound(root, cloud);
        RemotePage? reply = null;
        var reader = new PairLoopChecks.Reader(cloud, (cursor, token) => reply is { } page ? Task.FromResult(page with { Cursor = cursor }) : cloud.ContinueAsync(cursor, token));
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct); await db.Pairs.AddAsync(pair, ct);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, ct);
        var journal = new ScriptedJournal(9) { End = 100 }; var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(root, db.Observed, log, journal);
        await volume.AttachAsync(pair, () => new(pair, DriveType.Fixed), new(9, 100), () => { }, (_, _) => throw new InvalidDataException("Unexpected repair"), ct);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, TimeProvider.System);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); var pump = volume.RunAsync(stop.Token);
        try
        {
            // Pass: the held loop already waits at 150; the Save's check begins at end 200; the end then moves to 300.
            journal.End = 200; var held = volume.ReachedAsync(pair.Id, new(9, 150));
            var pass = loop.CaughtUpAsync(["D"], ct);
            journal.End = 300;
            journal.Steps.Writer.TryWrite(150); await held.WaitAsync(ct);
            journal.Steps.Writer.TryWrite(200);
            Check.Require((await pass.WaitAsync(ct))?.ToArray() is ["D"], "A reader past the check's own boundary failed the check while the journal end moved on");
            // The page's changed path touches its own folder, its parent and its child, but not a name that just begins with its letters.
            journal.Steps.Writer.TryWrite(300);
            reply = new([new("/Parent/a/b", null)], "", false);
            Check.Require((await loop.CaughtUpAsync(["a", "a/b", "a/bc", "a/b/c"], ct).WaitAsync(ct))?.ToArray() is ["a/bc"], "A changed path missed its own folder, parent or child, or touched a name that only begins with its letters");
            // Whoever needs only the first caught-up folder, as the start of a waiting removal does, looks at no more of them the more there are:
            // once to see that there is a folder at all, before anything is asked, and once at the first folder, which is caught up.
            var (few, many) = (new Folders(10), new Folders(100));
            foreach (var folders in new[] { few, many })
                Check.Require((await loop.CaughtUpAsync(folders, ct).WaitAsync(ct))?.FirstOrDefault() == "D0", "The first of the folders is not caught up");
            Check.Require(few.Looks == 2 && many.Looks == 2, $"For the first caught-up folder {few.Looks} of 10 were looked at, and {many.Looks} of 100");
            reply = null;
            // Miss: a journal pass fails while the check waits; the pump backs off and retries, and the check does not wait for it.
            journal.End = 350; var failed = loop.CaughtUpAsync(["D"], ct);
            journal.Steps.Writer.TryWrite(null);
            Check.Require(await failed.WaitAsync(ct) == null, "A check passed although the journal pass failed before the reader reached its boundary");
            // Miss: a check that begins while the reader is still failing does not wait for its retry.
            Check.Require(await loop.CaughtUpAsync(["D"], ct).WaitAsync(ct) == null, "A check begun during a failing reader's back-off waited for it");
            // Pass again: the retried read succeeds and the next check is proved.
            journal.Steps.Writer.TryWrite(350); await volume.ReachedAsync(pair.Id, new(9, 350)).WaitAsync(ct);
            Check.Require((await loop.CaughtUpAsync(["D"], ct).WaitAsync(ct))?.ToArray() is ["D"], "A recovered reader still failed the check");
            // Miss: the reader has not reached the boundary when the pair stops being observed.
            journal.End = 400; var miss = loop.CaughtUpAsync(["D"], ct);
            volume.Detach(pair.Id);
            Check.Require(await miss.WaitAsync(ct) == null, "A check passed although the reader never reached its boundary");
            // Miss: a check that begins after the reader stopped for good does not wait.
            stop.Cancel(); try { await pump; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            await volume.AttachAsync(pair, () => new(pair, DriveType.Fixed), new(9, 350), () => { }, (_, _) => throw new InvalidDataException("Unexpected repair"), ct);
            journal.End = 500;
            Check.Require(await loop.CaughtUpAsync(["D"], ct).WaitAsync(ct) == null, "A check begun after the reader stopped waited for it");
        }
        finally { stop.Cancel(); try { await pump; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
}
