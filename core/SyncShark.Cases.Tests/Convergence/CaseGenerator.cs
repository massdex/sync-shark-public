using SyncShark.Cases.Tests.Fakes;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Expands a random-family case row into its steps and expected end trees for one seed.</summary>
public static class CaseGenerator
{
    /// <summary>Same row, family and seed give the same steps, expected trees and expected moves on every platform.</summary>
    public static CaseRow Generate(CaseRow row, RandomFamily family, int seed)
    {
        var made = Steps(row, family, seed);
        return made with { Expected = made.Expected.Select(e => e with { Effects = Moves(made, e).ToArray() }).ToArray() };
    }

    // Each generated move settles by itself. One made in a pair's Dropbox is made on the PC; every pair over the same files then follows the PC in its own Dropbox.
    private static IEnumerable<ExpectedEffect> Moves(CaseRow row, ExpectedPair end)
    {
        const string inside = "Child/";
        var outer = row.Setup.Pairs[0].Pair;
        foreach (var move in row.Steps.OfType<Stimulus>().Where(s => s.Operation == StimulusKind.Move))
        {
            string from = move.Path, to = move.Target!;
            if (move.Pair == outer && end.Pair != outer)
            {
                if (!from.StartsWith(inside, StringComparison.Ordinal)) continue;
                (from, to) = (from[inside.Length..], to[inside.Length..]);
            }
            else if (move.Pair != outer && end.Pair == outer) (from, to) = (inside + from, inside + to);
            bool onPc = move.Pair == end.Pair && move.Side == Side.Remote;
            yield return new(onPc ? Side.Local : Side.Remote, onPc ? Op.MoveLocal : Op.MoveRemote, from, to);
        }
    }

    private static CaseRow Steps(CaseRow row, RandomFamily family, int seed)
    {
        var random = new Random(seed);
        int version = 0;
        byte[] Bytes() => [.. BitConverter.GetBytes(++version), .. BitConverter.GetBytes(random.Next())];
        var pair = row.Setup.Pairs[random.Next(row.Setup.Pairs.Count)].Pair;
        var side = random.Next(2) == 0 ? Side.Local : Side.Remote;
        var other = side == Side.Local ? Side.Remote : Side.Local;
        var file = "file-" + random.Next().ToString("x");
        var path = file;
        Stimulus Write(Side s, StimulusKind op, bool settle = true) => new(pair, s, op, path, Bytes: Bytes(), Settle: settle);
        // Generated rows use the same independent tree oracle as named rows, projected into each nested root.
        ExpectedPair[] End(string itemPath, byte[]? bytes, string owner, TextKey? note = null)
        {
            var outer = row.Setup.Pairs[0].Pair;
            var full = owner == outer ? itemPath : "Child/" + itemPath;
            return row.Expected.Select(e =>
            {
                List<TreeEntry> tree = e.Pair == outer ? [new("Child", null)] : [];
                if (bytes != null && (e.Pair == outer || full.StartsWith("Child/", StringComparison.Ordinal)))
                    tree.Add(new(e.Pair == outer ? full : full["Child/".Length..], bytes));
                return e with { PcTree = tree, RemoteTree = tree, Notices = note is { } key && e.Pair == owner ? [new(itemPath, key)] : e.Notices };
            }).ToArray();
        }
        List<CaseStep> steps = [];
        if (family == RandomFamily.OverlappingPairs)
        {
            // Shuffle two legal file histories and a restart. Either edit or move can come first after creation.
            Queue<CaseStep> History(PairStart owner, Side creator, string name)
            {
                var next = name + "-moved";
                var opposite = creator == Side.Local ? Side.Remote : Side.Local;
                bool moveFirst = random.Next(2) == 0;
                var queue = new Queue<CaseStep>();
                if (creator == Side.Local) queue.Enqueue(new InjectFault(owner.Pair, new(nameof(IRemoteWriter.UploadAsync), 0, 1, FaultKind.RateLimited)));
                queue.Enqueue(new Stimulus(owner.Pair, creator, StimulusKind.CreateFile, name, Bytes: Bytes(), Settle: true));
                var move = new Stimulus(owner.Pair, creator, StimulusKind.Move, name, next, Settle: true);
                if (moveFirst) queue.Enqueue(move);
                queue.Enqueue(new Stimulus(owner.Pair, opposite, StimulusKind.Edit, moveFirst ? next : name, Bytes: Bytes(), Settle: true));
                if (!moveFirst) queue.Enqueue(move);
                queue.Enqueue(new Stimulus(owner.Pair, opposite, StimulusKind.Delete, next, Settle: true));
                return queue;
            }
            var outer = row.Setup.Pairs[0];
            var inner = row.Setup.Pairs[^1];
            List<Queue<CaseStep>> ready = [History(outer, side, "Child/" + file), History(inner, other, file + "-other"), new([new Restart(pair, RestartKind.Clean, Settle: true)])];
            while (ready.Count != 0)
            {
                var queue = ready[random.Next(ready.Count)];
                steps.Add(queue.Dequeue());
                if (queue.Count == 0) ready.Remove(queue);
            }
            // Each history ends with a delete; the exported endpoint is the setup, independent of the interleaving.
            return row with { Steps = steps, CheckNotices = false, Expected = row.Expected.Zip(row.Setup.Pairs, (e, start) => e with { PcTree = start.RemoteTree, RemoteTree = start.RemoteTree }).ToArray() };
        }
        if (family == RandomFamily.OnlineOnly)
        {
            var otherFile = path + "-other";
            var first = Bytes();
            var next = Bytes();
            var sibling = Bytes();
            void Local(StimulusKind op, string name, byte[]? bytes = null) =>
                steps.Add(new Stimulus(pair, Side.Local, op, name, Bytes: bytes, Settle: true));
            steps.Add(new Stimulus(pair, Side.Remote, StimulusKind.CreateFile, path, Bytes: first, Settle: true));
            Local(StimulusKind.OpenFile, path, first);
            Local(StimulusKind.Edit, path, next);
            Local(StimulusKind.FreeSpace, path);
            Local(StimulusKind.KeepOnPc, path);
            steps.Add(new Stimulus(pair, Side.Remote, StimulusKind.CreateFile, otherFile, Bytes: sibling, Settle: true));
            Local(StimulusKind.RegistrationLoss, otherFile);
            Local(StimulusKind.OpenFile, otherFile, sibling);
            var resetFile = side == Side.Local ? path : otherFile;
            Local(StimulusKind.FreeSpace, resetFile);
            Local(StimulusKind.Reset, resetFile);
            TreeEntry[] end = [new(path, next), new(otherFile, sibling)];
            return row with { Steps = steps, Expected = [row.Expected.Single() with { PcTree = end, RemoteTree = end }] };
        }
        if (family == RandomFamily.FirstSync)
        {
            var inner = row.Setup.Pairs[^1];
            var stamp = DateTimeOffset.UnixEpoch.AddDays(1);
            var local = new TreeEntry("Child/" + file, Bytes(), stamp);
            var remote = new TreeEntry(file, [.. Bytes(), 0], stamp);
            var first = inner with { FirstSyncDone = false, RemoteTree = [.. inner.RemoteTree, remote] };
            return row with { Expected = End(file, remote.Bytes, inner.Pair, TextKey.InfoTieRemoteWon), Setup = new([.. row.Setup.PcTree, local], row.Setup.Pairs.Select(p => p.Pair == inner.Pair ? first : p with { FirstSyncDone = true }).ToArray()), Steps = [new Stimulus(inner.Pair, Side.Local, StimulusKind.Repair, "", Settle: true)] };
        }
        if (family == RandomFamily.Exclusions) steps.Add(new Stimulus(pair, side, StimulusKind.AddExclusion, path, Settle: true));
        if (family == RandomFamily.FaultsAndRestarts) steps.Add(new InjectFault(pair, new(nameof(IRemoteWriter.UploadAsync), 0, 1, FaultKind.RateLimited)));
        if (family == RandomFamily.FolderDeletes)
        {
            steps.Add(new Stimulus(pair, side, StimulusKind.CreateFolder, path));
            steps.Add(new Stimulus(pair, side, StimulusKind.CreateFile, path + "/item", Bytes: Bytes(), Settle: true));
            steps.Add(new Stimulus(pair, other, StimulusKind.Delete, path, Settle: true));
        }
        else
        {
            steps.Add(Write(family == RandomFamily.FaultsAndRestarts ? Side.Local : side, StimulusKind.CreateFile));
            switch (family)
            {
                case RandomFamily.Conflicts:
                    var stamp = DateTimeOffset.UnixEpoch.AddDays(1);
                    steps.Add(Write(side, StimulusKind.Edit, false) with { Modified = stamp });
                    steps.Add(Write(other, StimulusKind.Edit) with { Modified = stamp });
                    break;
                case RandomFamily.Moves:
                    steps.Add(new Stimulus(pair, other, StimulusKind.Move, path, path + "-moved", Settle: true));
                    break;
                case RandomFamily.Exclusions:
                    steps.Add(new Stimulus(pair, side, StimulusKind.RemoveExclusion, path, Settle: true));
                    break;
                case RandomFamily.FaultsAndRestarts:
                    steps.Add(new Restart(pair, RestartKind.Clean, Settle: true));
                    break;
                case RandomFamily.Churn:
                    steps.Add(Write(Side.Local, StimulusKind.SafeSave, false));
                    steps.Add(Write(Side.Local, StimulusKind.SafeSave));
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(family));
            }
        }
        var writes = steps.OfType<Stimulus>().Where(s => s.Bytes != null);
        var winner = family == RandomFamily.Conflicts ? writes.Last(s => s.Side == Side.Remote) : writes.Last();
        return row with
        {
            Steps = steps,
            Expected = End(family == RandomFamily.Moves ? path + "-moved" : path,
            family == RandomFamily.FolderDeletes ? null : winner.Bytes, pair, family == RandomFamily.Conflicts ? TextKey.InfoTieRemoteWon : null)
        };
    }
}
