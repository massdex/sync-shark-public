namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Compares the end of a case with its row: trees, moves, notices and recoverable versions.</summary>
internal sealed class EndCheck(CaseContext context, CaseEngine engine, VersionCustody custody)
{
    internal async Task Run()
    {
        foreach (var e in context.Row.Expected)
        {
            var p = engine.Pairs[e.Pair];
            var def = (await engine.Db.Pairs.ListAsync(context.Ct)).Single(d => d.Id == e.Pair);
            var local = context.Pc.Local(def.LocalRoot).ToList();
            var remote = TreeCompare.Remote(p.Account, def.RemoteRoot).Tree;
            if ((TreeCompare.Difference(e.PcTree, local) ?? TreeCompare.Difference(e.RemoteTree, remote)) is { } differs)
                Console.WriteLine(await Where(PathNames.Child(p.Root, differs)));
            TreeCompare.Equal(e.PcTree, local, e.Pair + ": WRONG-OUTCOME PC");
            TreeCompare.Equal(e.RemoteTree, remote, e.Pair + ": WRONG-OUTCOME Dropbox");
            var batch = p.Log.Batch!;
            HashSet<ExpectedNotice> seen;
            lock (batch) {
                if (context.Row.TurnSize != null)
                    Check.Require(batch.RejectedStage == null, $"{context.Row.Id} pair={p.Def.Id}: unexpected Repair: {batch.RejectedStage}; Dropbox listing observed={batch.DropboxListed}");
                TreeCompare.Multiset(e.Effects, batch.Moves, $"{context.Row.Id} pair={p.Def.Id}: moves [{string.Join(", ", batch.Moves)}]");
                seen = [..batch.Notices];
            }
            if (e.PairError is {} error) Check.Require(def.LastError == error.ToString(), $"{context.Row.Id}: expected pair error {error}, got {def.LastError}");
            Check.Require(p.Log.SourceRead == null, $"{context.Row.Id}: unexpected source read for {p.Log.SourceRead}");
            foreach (var path in e.BasedWithoutNeedHash ?? [])
                Check.Require(engine.Db.Pairs.Find(e.Pair, PathNames.Key(path))?.Base != null, $"{context.Row.Id}: missing base for {path}");
            if (context.Row.CheckNotices) {
                List<ExpectedNotice> notices = [];
                await foreach (var n in engine.Db.Notices.NoticesAsync(p.Def.Id, context.Ct)) notices.Add(new(n.Path, Enum.Parse<TextKey>(n.Error)));
                // These two notes are informational and not compared; every other notice must match exactly.
                static bool Checked(ExpectedNotice n) => n.Cause is not (TextKey.InfoFolderKept or TextKey.InfoMoveDeleted);
                // The store keeps the notice of the version that won. A later feed observation can clear another note; the original write still records it.
                foreach (var expected in e.Notices.Where(Checked)) Check.Require(notices.Contains(expected) || !(NoticeKeys.ReplacedLocal(expected.Cause.ToString()) || expected.Cause == TextKey.InfoNewestPcWon) && seen.Contains(expected), $"{context.Row.Id}: missing {expected}; actual {string.Join(",", notices)}");
                Check.Require(notices.Where(Checked).All(e.Notices.Contains), $"{context.Row.Id}: unexpected notices: {string.Join(",", notices)}");
            }
            custody.AssertRecoverable(p, local, remote);
        }
    }

    // A wrong outcome's path on the device and in each pair's Dropbox and store, as the last settle sample left them.
    private async Task<string> Where(string path)
    {
        List<string> lines = [];
        var head = engine.Volume.Head();
        foreach (var q in engine.Pairs.Values)
        {
            if (PathNames.RelativeUnderDropboxRoot(q.Root, path) is not { } rel) continue;
            var key = PathNames.Key(rel);
            var expected = context.Row.Expected.SingleOrDefault(x => x.Pair == q.Def.Id);
            string Digest(IEnumerable<TreeEntry>? tree) => TreeCompare.Digest(tree?.FirstOrDefault(t => t.Path == rel));
            var remote = TreeCompare.Remote(q.Account, q.Def.RemoteRoot);
            var facts = q.Account.Snapshot(q.Def.RemoteRoot).Entries.FirstOrDefault(r => PathNames.RelativeUnderDropboxRoot(q.Def.RemoteRoot, r.Path) == rel)?.Facts;
            long? due = null, earliest = null;
            await foreach (var d in engine.Db.Observed.DirtyKeysAsync(q.Def.Id, context.Ct))
                if (!d.Ignored) { earliest = Math.Min(earliest ?? long.MaxValue, d.NextTryMs); if (d.Key == key) due = d.NextTryMs; }
            var item = engine.Db.Pairs.Find(q.Def.Id, key);
            lines.Add($"where {q.Def.Id} {rel}: device={Digest(context.Pc.Local(q.Def.LocalRoot))} expected={Digest(expected?.PcTree)}; " +
                $"dropbox={Digest(remote.Tree)} rev={facts?.Rev} expected={Digest(expected?.RemoteTree)}; " +
                $"cursor={await engine.Db.Observed.RemoteCursorAsync(q.Def.Id, context.Ct)}/{remote.Cursor} localCaughtUp={engine.Volume.CaughtUp(q.Def.Id, head)} dirtyDue={due} earliestDue={earliest} phase={q.Loop.Status.Phase}; " +
                $"store local={item?.Local} remote={item?.Remote} base={item?.Base} tries={item?.Tries} error={item?.LastError}");
        }
        return string.Join("\n", lines);
    }
}
