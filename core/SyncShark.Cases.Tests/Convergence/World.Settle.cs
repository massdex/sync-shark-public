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
            var budget = TimeSpan.FromSeconds(EngineSettings.QuietSeconds);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(budget);
            var token = deadline.Token;
            var producers = Task.WhenAny(Tasks);
            async Task CheckProducers() {
                var stopped = await producers;
                await stopped;
                throw new InvalidOperationException($"{row.Id}, seed {caseSeed}: observer or pair loop stopped during settle");
            }
            string? previous = null;
            bool stable = false;
            long samples = 0;
            var made = volume.Head();
            try {
                // Hold fake time until the local changes preceding this settle have been observed.
                var reached = Task.WhenAll(pairs.Values.Select(p => volume.ReachedAsync(p.Def.Id, made)));
                await Task.WhenAny(reached, producers).WaitAsync(token);
                if (producers.IsCompleted) await CheckProducers();
                await reached;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var head = volume.Head();
                    if (producers.IsCompleted) await CheckProducers();
                    bool quiet = true;
                    bool trace = row.Random?.Family == RandomFamily.OnlineOnly && System.Numerics.BitOperations.IsPow2(++samples);
                    var signature = new List<string>();
                    foreach (var p in pairs.Values)
                    {
                        var status = p.Loop.Status;
                        signature.Add($"{status}:{p.Log.Count}");
                        if (trace) Console.WriteLine($"settle {samples}: {status.Phase}, events={p.Log.Count}");
                        if (status.Phase != PairPhase.Idle) { quiet = false; continue; }
                        var cursor = p.Account.HeadCursor(p.Def.RemoteRoot);
                        signature.Add(cursor);
                        var caught = volume.CaughtUp(p.Def.Id, head) && await db.Observed.RemoteCursorAsync(p.Def.Id, token) == cursor;
                        if (trace && !caught) Console.WriteLine("settle: awaiting feed cursor");
                        quiet &= caught;
                        if (caught) Heal(p);
                        HashSet<string>? failures = null;
                        if (row.Expected.Any(e => e.Pair == p.Def.Id && e.State == EndState.Failing))
                            await foreach (var notice in db.Pairs.NoticesAsync(p.Def.Id, token))
                                if (notice.Path != null && notice.Error.StartsWith("Fail", StringComparison.Ordinal)) (failures ??= []).Add(PathNames.Key(notice.Path));
                        await foreach (var dirty in db.Observed.DirtyKeysAsync(p.Def.Id, token))
                            if (!dirty.Ignored && dirty.NextTryMs != long.MaxValue && failures?.Contains(dirty.Key) != true) {
                                quiet = false;
                                if (trace) Console.WriteLine($"settle: outstanding {dirty.Key}, next={dirty.NextTryMs}");
                            }
                        quiet &= ReferenceEquals(p.Loop.Status, status) && cursor == p.Account.HeadCursor(p.Def.RemoteRoot);
                    }

                    string current = string.Join("\n", signature);
                    if (previous == current)
                    {
                        if (quiet && stable) {
                            foreach (var p in pairs.Values) RecordCustody(p);
                            return;
                        }
                        clock.AdvanceToNextTimer();
                    }

                    previous = current;
                    stable = quiet;
                    await Task.Yield();
                }
            } catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested) {
                var detail = pairs.Values.Select(p => $"{p.Def.Id}: phase={p.Loop.Status.Phase} localTarget={made} remoteHead={p.Account.HeadCursor(p.Def.RemoteRoot)}");
                throw new TimeoutException($"{row.Id}, seed {caseSeed}: did not settle within {budget}: {string.Join(" | ", detail)}");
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
                if (row.Random?.Family == RandomFamily.OverlappingPairs)
                    TreeCompare.Equal(local, remote, e.Pair + ": generated endpoints differ");
                else {
                    if ((TreeCompare.Difference(e.PcTree, local) ?? TreeCompare.Difference(e.RemoteTree, remote)) is { } differs)
                        Console.WriteLine(await Where(PathNames.Child(p.Root, differs)));
                    TreeCompare.Equal(e.PcTree, local, e.Pair + ": WRONG-OUTCOME PC");
                    TreeCompare.Equal(e.RemoteTree, remote, e.Pair + ": WRONG-OUTCOME Dropbox");
                }
                var batch = p.Log.Batch!;
                HashSet<ExpectedNotice> seen;
                lock (batch) {
                    if (row.TurnSize != null) {
                        Check.Require(batch.RejectedStage == null, $"{row.Id} pair={p.Def.Id}: unexpected Repair: {batch.RejectedStage}; Dropbox listing observed={batch.DropboxListed}");
                        foreach (var (move, count) in batch.Moves)
                            Check.Require(count == e.Effects.Count(x => x == move), $"{row.Id}: {move} occurred {count} times");
                    }
                    seen = [..batch.Notices];
                }
                if (e.PairError is {} error) Check.Require(def.LastError == error.ToString(), $"{row.Id}: expected pair error {error}, got {def.LastError}");
                Check.Require(p.Log.SourceRead == null, $"{row.Id}: unexpected source read for {p.Log.SourceRead}");
                foreach (var path in e.BasedWithoutNeedHash ?? [])
                    Check.Require(db.Pairs.Find(e.Pair, PathNames.Key(path))?.Base != null, $"{row.Id}: missing base for {path}");
                if (row.CheckNotices) {
                    List<ExpectedNotice> notices = [];
                    await foreach (var n in db.Pairs.NoticesAsync(p.Def.Id, ct)) notices.Add(new(n.Path, Enum.Parse<TextKey>(n.Error)));
                    // A later feed observation can clear an informational note; the original write still records it.
                    foreach (var expected in e.Notices) Check.Require(notices.Contains(expected) || seen.Contains(expected), $"{row.Id}: missing {expected}; actual {string.Join(",", notices)}");
                    // A folder whose last step deleted it but the end tree keeps was retained because contents survived;
                    // it may carry the kept-folder note, as whether the delete ran and was refused depends on turn order. A recreated folder may not.
                    bool Kept(ExpectedNotice n) => n.Cause == TextKey.InfoFolderKept && e.PcTree.Any(t => t.Bytes == null && t.Path == n.Path) &&
                        row.Steps.OfType<Stimulus>().LastOrDefault(s => s.Pair == e.Pair && s.Path == n.Path)?.Operation == StimulusKind.Delete;
                    // A moved folder with no opposite source is copied item by item. Each matched child can report its own missing source.
                    bool MovedChild(ExpectedNotice n) => n is { Cause: TextKey.InfoMoveDeleted, Path: {} path } &&
                        e.PcTree.Any(t => t.Path == path) && row.Steps.OfType<Stimulus>().Any(move =>
                            move.Pair == e.Pair && move is { Operation: StimulusKind.Move, Target: {} to } &&
                            e.Notices.Contains(new(to, n.Cause)) && PathNames.RelativeUnderDropboxRoot(to, path) is {} child &&
                            row.Setup.PcTree.Any(t => t.Path == PathNames.Child(move.Path, child)));
                    Check.Require(notices.All(n => Kept(n) || e.Notices.Contains(n) || MovedChild(n)), $"{row.Id}: unexpected notices: {string.Join(",", notices)}");
                }
                var recovered = local.Concat(remote).Where(v => v.Bytes != null).Select(v => VersionLedger.Id(v.Bytes!));
                var bin = pc.RecoveredFiles().ToLookup(v => v.Digest, v => v.Path);
                var livePc = local.Where(v => v.Access == EntryAccess.Normal && v.Bytes != null).ToLookup(v => VersionLedger.Id(v.Bytes!), v => v.Path);
                foreach (var (key, versions) in resident.Where(x => x.Key.Pair == e.Pair))
                    foreach (var (fileId, digest) in versions) {
                        var original = PathNames.Child(p.Root, key.Path);
                        Check.Require(bin[digest].Any(path => path == null || PathNames.Same(path, original)) ||
                            livePc[digest].Any(path => pc.FileId(pc.At(PathNames.Child(p.Root, path))) == fileId),
                            $"{row.Id}: missing resident version in PC recycle bin: {key.Path} {digest}");
                    }
                p.Ledger.AssertRecoverable(recovered.Concat(p.Account.History.Select(v =>
                {
                    using var f = p.Account.OpenRevision(v.Rev!);
                    return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
                })).Concat(bin.Select(group => group.Key)));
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
