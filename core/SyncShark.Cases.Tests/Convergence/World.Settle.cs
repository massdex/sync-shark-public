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
            static string Signature(TreeEntry e) => e.Path + ":" + e.Access + ":" + (e.Bytes == null ? "/" : VersionLedger.Id(e.Bytes));
            // Use the same real-time quiet interval as the journal catch-up fixture.
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var budget = TimeSpan.FromSeconds(EngineSettings.QuietSeconds);
            string? previous = null;
            bool stable = false;
            long samples = 0;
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
                TreeCompare.Equal(e.PcTree, local, e.Pair + ": WRONG-OUTCOME PC");
                TreeCompare.Equal(e.RemoteTree, remote, e.Pair + ": WRONG-OUTCOME Dropbox");
                if (row.TurnSize != null) {
                    var batch = p.Log.Batch!;
                    HashSet<ExpectedNotice> seen;
                    lock (batch) {
                        Check.Require(!batch.Repaired, $"{row.Id}: unexpected Repair");
                        if (e.Effects.Count != 0) TreeCompare.Multiset(e.Effects.Select(x => (x.Operation.ToString(), x.Target ?? x.Path, x.Side.ToString(), x.Target == null ? "" : x.Path)), batch.Effects, row.Id);
                        seen = [..batch.Notices];
                    }
                    if (row.CheckNotices) {
                        List<ExpectedNotice> notices = [];
                        await foreach (var n in db.Pairs.NoticesAsync(p.Def.Id, ct)) notices.Add(new(n.Path, Enum.Parse<TextKey>(n.Error)));
                        // A later feed observation can clear an informational note; the original write still records it.
                        foreach (var expected in e.Notices) Check.Require(notices.Contains(expected) || seen.Contains(expected), $"{row.Id}: missing {expected}; actual {string.Join(",", notices)}");
                        // A folder a step deleted that the end tree keeps may carry the kept-folder note: whether the delete ran and was refused depends on turn order.
                        bool Kept(ExpectedNotice n) => n.Cause == TextKey.InfoFolderKept && e.PcTree.Any(t => t.Bytes == null && t.Path == n.Path) &&
                            row.Steps.Any(s => s is Stimulus { Operation: StimulusKind.Delete } d && d.Pair == e.Pair && d.Path == n.Path);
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
    }
}
