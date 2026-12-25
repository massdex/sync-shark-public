using System.Threading.Channels;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;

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

    public static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var ct = deadline.Token;
        using var pc = new Convergence.PcUser(); var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(TimeProvider.System); var pair = await RepairChecks.Bound(root, cloud);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct); await db.Pairs.AddAsync(pair, ct);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, ct);
        var journal = new ScriptedJournal(9) { End = 100 }; var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(root, db.Observed, log, journal);
        await volume.AttachAsync(pair, () => new(pair, DriveType.Fixed), new(9, 100), () => { }, (_, _) => throw new InvalidDataException("Unexpected repair"), ct);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => (cloud, cloud), SettingsParser.Load(), log, TimeProvider.System);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); var pump = volume.RunAsync(stop.Token);
        try
        {
            // Pass: the held loop already waits at 150; the Save's check begins at end 200; the end then moves to 300.
            journal.End = 200; var held = volume.ReachedAsync(pair.Id, new(9, 150));
            var pass = loop.CaughtUpAsync(["D"], ct);
            journal.End = 300;
            journal.Steps.Writer.TryWrite(150); await held.WaitAsync(ct);
            journal.Steps.Writer.TryWrite(200);
            Check.Require((await pass.WaitAsync(ct)).SequenceEqual(["D"]), "A reader past the check's own boundary failed the check while the journal end moved on");
            // Miss: a journal pass fails while the check waits; the pump backs off and retries, and the check does not wait for it.
            journal.End = 350; var failed = loop.CaughtUpAsync(["D"], ct);
            journal.Steps.Writer.TryWrite(null);
            Check.Require((await failed.WaitAsync(ct)).Count == 0, "A check passed although the journal pass failed before the reader reached its boundary");
            // Miss: a check that begins while the reader is still failing does not wait for its retry.
            Check.Require((await loop.CaughtUpAsync(["D"], ct).WaitAsync(ct)).Count == 0, "A check begun during a failing reader's back-off waited for it");
            // Pass again: the retried read succeeds and the next check is proved.
            journal.Steps.Writer.TryWrite(350); await volume.ReachedAsync(pair.Id, new(9, 350)).WaitAsync(ct);
            Check.Require((await loop.CaughtUpAsync(["D"], ct).WaitAsync(ct)).SequenceEqual(["D"]), "A recovered reader still failed the check");
            // Miss: the reader has not reached the boundary when the pair stops being observed.
            journal.End = 400; var miss = loop.CaughtUpAsync(["D"], ct);
            volume.Detach(pair.Id);
            Check.Require((await miss.WaitAsync(ct)).Count == 0, "A check passed although the reader never reached its boundary");
            // Miss: a check that begins after the reader stopped for good does not wait.
            stop.Cancel(); try { await pump; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            await volume.AttachAsync(pair, () => new(pair, DriveType.Fixed), new(9, 350), () => { }, (_, _) => throw new InvalidDataException("Unexpected repair"), ct);
            journal.End = 500;
            Check.Require((await loop.CaughtUpAsync(["D"], ct).WaitAsync(ct)).Count == 0, "A check begun after the reader stopped waited for it");
        }
        finally { stop.Cancel(); try { await pump; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
}
