using SyncShark.Core.Act;
using SyncShark.Dropbox;
using SyncShark.Host;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Store;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

public sealed partial class World
{
    private sealed partial class Session
    {
        async Task Settle()
        {
            static string Signature(TreeEntry e) => e.Path + ":" + TreeCompare.Digest(e);
            // Use the same real-time quiet interval as the journal catch-up fixture.
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var budget = TimeSpan.FromSeconds(EngineSettings.QuietSeconds);
            string? previous = null;
            bool stable = false;
            long samples = 0;
            // Fake time moves only after every PC change made so far is observed, so a held Dropbox page never lands before a slower PC feed.
            var made = volume.Head();
            foreach (var p in pairs.Values)
                await volume.ReachedAsync(p.Def.Id, made).WaitAsync(ct);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (elapsed.Elapsed >= budget) {
                    // A build-stopping settle timeout must say why it never became quiet: phase, feed catch-up and outstanding retries.
                    var detail = new List<string>(); var readHead = volume.Head();
                    foreach (var p in pairs.Values) {
                        var caught = volume.CaughtUp(p.Def.Id, readHead) && await db.Observed.RemoteCursorAsync(p.Def.Id, ct) == TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Cursor;
                        var dirty = new List<string>();
                        await foreach (var dk in db.Observed.DirtyKeysAsync(p.Def.Id, ct)) if (!dk.Ignored) dirty.Add($"{dk.Key}@{dk.NextTryMs}");
                        detail.Add($"{p.Def.Id}: phase={p.Loop.Status.Phase}, caughtUp={caught}, dirty=[{string.Join(",", dirty)}]");
                    }
                    throw new TimeoutException($"{row.Id}: did not settle within {budget}: {string.Join(" | ", detail)}");
                }
                var head = volume.Head();
                foreach (var task in Tasks.Where(t => t.IsCompleted))
                    await task;
                bool quiet = true;
                bool trace = row.Random?.Family == RandomFamily.OnlineOnly && System.Numerics.BitOperations.IsPow2(++samples);
                var signature = new List<string>();
                foreach (var p in pairs.Values)
                {
                    var status = p.Loop.Status;
                    signature.Add($"{status}:{p.Log.Count}");
                    if (trace) Console.WriteLine($"settle {samples}: {status.Phase}, events={p.Log.Count}");
                    if (status.Phase != PairPhase.Idle) { quiet = false; continue; }
                    var remote = TreeCompare.Remote(p.Account, p.Def.RemoteRoot);
                    var caught = volume.CaughtUp(p.Def.Id, head) && await db.Observed.RemoteCursorAsync(p.Def.Id, ct) == remote.Cursor;
                    if (trace && !caught) Console.WriteLine("settle: awaiting feed cursor");
                    quiet &= caught;
                    if (caught) Heal(p);
                    HashSet<string>? failures = null;
                    if (row.Expected.Any(e => e.Pair == p.Def.Id && e.State == EndState.Failing))
                        await foreach (var notice in db.Pairs.NoticesAsync(p.Def.Id, ct))
                            if (notice.Path != null && notice.Error.StartsWith("Fail", StringComparison.Ordinal)) (failures ??= []).Add(PathNames.Key(notice.Path));
                    await foreach (var dirty in db.Observed.DirtyKeysAsync(p.Def.Id, ct))
                        if (!dirty.Ignored && dirty.NextTryMs != long.MaxValue && failures?.Contains(dirty.Key) != true) {
                            quiet = false;
                            if (trace) Console.WriteLine($"settle: outstanding {dirty.Key}, next={dirty.NextTryMs}");
                        }
                    List<TreeEntry> local;
                    lock (pc) local = pc.Local(p.Def.LocalRoot, inFlight: true).ToList();
                    signature.AddRange(local.OrderBy(e => e.Path, StringComparer.Ordinal).Select(Signature));
                    signature.Add("Dropbox");
                    signature.AddRange(remote.Tree.OrderBy(e => e.Path, StringComparer.Ordinal).Select(Signature));
                    quiet &= ReferenceEquals(p.Loop.Status, status);
                }

                string current = string.Join("\n", signature);
                if (previous == current)
                {
                    if (quiet && stable)
                        return;
                    clock.AdvanceToNextTimer();
                }

                previous = current;
                stable = quiet;
                await Task.Yield();
            }
        }

        private async Task AssertEnd()
        {
            foreach (var e in row.Expected)
            {
                var p = pairs[e.Pair];
                var def = (await db.Pairs.ListAsync(ct)).Single(d => d.Id == e.Pair);
                var local = pc.Local(def.LocalRoot).ToList();
                var remote = TreeCompare.Remote(p.Account, def.RemoteRoot).Tree;
                if ((TreeCompare.Difference(e.PcTree, local) ?? TreeCompare.Difference(e.RemoteTree, remote)) is { } differs)
                    Console.WriteLine(await Where(PathNames.Child(p.Root, differs)));
                TreeCompare.Equal(e.PcTree, local, e.Pair + ": WRONG-OUTCOME PC");
                TreeCompare.Equal(e.RemoteTree, remote, e.Pair + ": WRONG-OUTCOME Dropbox");
                if (row.TurnSize != null) {
                    var batch = p.Log.Batch!;
                    HashSet<ExpectedNotice> seen;
                    lock (batch) {
                        Check.Require(batch.RejectedStage == null, $"{row.Id} pair={p.Def.Id}: unexpected Repair: {batch.RejectedStage}; Dropbox listing observed={batch.DropboxListed}");
                        if (e.Effects.Count != 0) TreeCompare.Multiset(e.Effects.Select(x => (x.Operation.ToString(), x.Target ?? x.Path, x.Side.ToString(), x.Target == null ? "" : x.Path)), batch.Effects, row.Id);
                        seen = [..batch.Notices];
                    }
                    if (row.CheckNotices) {
                        List<ExpectedNotice> notices = [];
                        await foreach (var n in db.Pairs.NoticesAsync(p.Def.Id, ct)) notices.Add(new(n.Path, Enum.Parse<TextKey>(n.Error)));
                        // A later feed observation can clear an informational note; the original write still records it.
                        foreach (var expected in e.Notices) Check.Require(notices.Contains(expected) || seen.Contains(expected), $"{row.Id}: missing {expected}; actual {string.Join(",", notices)}");
                        // A folder whose last step deleted it but the end tree keeps was retained because contents survived;
                        // it may carry the kept-folder note, as whether the delete ran and was refused depends on turn order. A recreated folder may not.
                        bool Kept(ExpectedNotice n) => n.Cause == TextKey.InfoFolderKept && e.PcTree.Any(t => t.Bytes == null && t.Path == n.Path) &&
                            row.Steps.OfType<Stimulus>().LastOrDefault(s => s.Pair == e.Pair && s.Path == n.Path)?.Operation == StimulusKind.Delete;
                        Check.Require(notices.All(n => Kept(n) || e.Notices.Any(ex => ex.Cause == n.Cause)), $"{row.Id}: unexpected notices: {string.Join(",", notices)}");
                    }
                }
                var live = Entries(p);
                var recovered = live.Where(v => v.Bytes != null).Select(v => VersionLedger.Id(v.Bytes!));
                p.Ledger.AssertRecoverable(recovered.Concat(p.Account.History.Select(v =>
                {
                    using var f = p.Account.OpenRevision(v.Rev!);
                    return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
                })).Concat(pc.RecoveredVersions()));
            }

        }

        // A wrong outcome's path on the device and in each pair's Dropbox and store, as the last settle sample left them.
        private async Task<string> Where(string path)
        {
            List<string> lines = [];
            var head = volume.Head();
            foreach (var q in pairs.Values)
            {
                if (PathNames.RelativeUnderDropboxRoot(q.Root, path) is not { } rel) continue;
                var key = PathNames.Key(rel);
                var expected = row.Expected.SingleOrDefault(x => x.Pair == q.Def.Id);
                string Digest(IEnumerable<TreeEntry>? tree) => TreeCompare.Digest(tree?.FirstOrDefault(t => t.Path == rel));
                var remote = TreeCompare.Remote(q.Account, q.Def.RemoteRoot);
                var facts = q.Account.Snapshot(q.Def.RemoteRoot).Entries.FirstOrDefault(r => PathNames.RelativeUnderDropboxRoot(q.Def.RemoteRoot, r.Path) == rel)?.Facts;
                long? due = null, earliest = null;
                await foreach (var d in db.Observed.DirtyKeysAsync(q.Def.Id, ct))
                    if (!d.Ignored) { earliest = Math.Min(earliest ?? long.MaxValue, d.NextTryMs); if (d.Key == key) due = d.NextTryMs; }
                var item = db.Pairs.Find(q.Def.Id, key);
                lines.Add($"where {q.Def.Id} {rel}: device={Digest(pc.Local(q.Def.LocalRoot))} expected={Digest(expected?.PcTree)}; " +
                    $"dropbox={Digest(remote.Tree)} rev={facts?.Rev} expected={Digest(expected?.RemoteTree)}; " +
                    $"cursor={await db.Observed.RemoteCursorAsync(q.Def.Id, ct)}/{remote.Cursor} localCaughtUp={volume.CaughtUp(q.Def.Id, head)} dirtyDue={due} earliestDue={earliest} phase={q.Loop.Status.Phase}; " +
                    $"store local={item?.Local} remote={item?.Remote} base={item?.Base} tries={item?.Tries} error={item?.LastError}");
            }
            return string.Join("\n", lines);
        }
    }
}
