using SyncShark.Core.Act;
using SyncShark.Dropbox;
using SyncShark.Host;
using SyncShark.Cli.Shared;
using SyncShark.Core.Store;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>Runs shared convergence cases against one platform's device fixture and the fake Dropbox, on one deterministic clock.</summary>
public sealed partial class World(WorldKind kind, int seed, Func<FakeTimeProvider, IDeviceFixture> device)
{
    private sealed class Log(ExpectedPair? expected = null, bool trace = false, bool walksEveryStart = false) : ILog
    {
        internal BatchEvidence? Batch = expected == null ? null : new(expected, walksEveryStart);
        internal void ResetBatch() { if (expected != null) Volatile.Write(ref Batch, new(expected, walksEveryStart)); }
        internal volatile string? SourceRead;
        private long count;
        internal long Count => Interlocked.Read(ref count);
        private string? lastFailure;
        public void Line(string text)
        {
            Volatile.Read(ref Batch)?.Observe(text);
            var sequence = Interlocked.Increment(ref count);
            if (!trace) return;
            // A looping action still leaves evidence without flooding CI or storing its history.
            var failure = text.StartsWith("Wait" + LogLine.FieldSeparator, StringComparison.Ordinal) ||
                text.StartsWith("Failed" + LogLine.FieldSeparator, StringComparison.Ordinal);
            if ((failure && Interlocked.Exchange(ref lastFailure, text) != text) || System.Numerics.BitOperations.IsPow2(sequence))
                Console.WriteLine($"event {sequence}: {text}");
        }
    }

    // Keep transient notices and the counted moves, not a transcript of the sync.
    private sealed class BatchEvidence(ExpectedPair expected, bool walksEveryStart)
    {
        internal readonly Dictionary<ExpectedEffect, int> Moves = expected.Effects.Where(e => e.Operation.IsMove()).Distinct().ToDictionary(e => e, _ => 0);
        internal readonly HashSet<ExpectedNotice> Notices = [];
        internal string? RejectedStage;
        internal bool DropboxListed;
        private string? stage;
        private bool refreshed, resuming;
        internal void Observe(string line)
        {
            if (!RunEvent.TryParse(line, out var item)) return;
            lock (this) {
                // Where every session start walks the PC, the one automatic whole-pair walk after the engine's own refresh resumes the session; any other walk is a Repair.
                if (item is { Kind: RunEventKind.Stage, What: nameof(Actor.Relist) }) refreshed = walksEveryStart;
                if (item.RepairStage && item.Outcome == LogLine.InProgressOutcome)
                {
                    resuming = refreshed && item.FullRepair && item.Detail == LogLine.Automatic;
                    stage = RejectedStage == null ? line : null;
                    if (stage != null) DropboxListed = false;
                    if (!resuming) RejectedStage ??= stage;
                    refreshed = false;
                }
                // The resuming walk is local only: a whole-pair Dropbox listing (a page or its failure) makes it a full Repair.
                if (stage != null && item.What is (nameof(TextKey.StageDropboxPages) or nameof(TextKey.ReadDropboxFailed))) {
                    DropboxListed = true;
                    if (resuming && item.Path.Length == 0) RejectedStage ??= stage;
                }
                if (item.Kind != RunEventKind.Effect) return;
                if (Moves.Count != 0 && Enum.TryParse<Op>(item.What, out var op) && op.IsMove() && Enum.TryParse<Side>(item.Outcome, out var side)) {
                    var move = new ExpectedEffect(side, op, item.Detail, item.Path);
                    if (Moves.TryGetValue(move, out var count)) Moves[move] = count + 1;
                }
                var reason = item.Detail.Split('\t', 2)[0];
                foreach (var notice in expected.Notices)
                    if (notice.Path == item.Path && reason == notice.Cause.ToString()) Notices.Add(notice);
            }
        }
    }

    private sealed record Pair(PairDef Def, string Root, FakeDropbox Account, PairLoop Loop, Log Log, VersionLedger Ledger);
    internal static void ChangeRemote(FakeDropboxUser user, string root, Stimulus s)
    {
        var p = PathNames.RootedDropboxPath(root, s.Path);
        switch (s.Operation)
        {
            case StimulusKind.ReplaceFileWithFolder:
                user.Delete(p);
                goto case StimulusKind.CreateFolder;
            case StimulusKind.CreateFolder:
                user.CreateFolder(p);
                break;
            case StimulusKind.ReplaceFolderWithFile:
                user.Account.ReplaceFolder(p,s.Bytes!,s.Modified?.ToUnixTimeSeconds()); break;
            case StimulusKind.CreateFile:
                user.Create(p, s.Bytes!, s.Modified?.ToUnixTimeSeconds());
                break;
            case StimulusKind.Edit:
                user.Edit(p, s.Bytes!, s.Modified?.ToUnixTimeSeconds());
                break;
            case StimulusKind.Move:
            case StimulusKind.RenameCase:
                user.Move(p, PathNames.RootedDropboxPath(root, PathNames.NormalizeRelative(s.Target!)));
                break;
            case StimulusKind.Delete:
                user.Delete(p);
                break;
            default:
                throw new InvalidDataException($"Not a remote operation: {s.Operation}");
        }
    }

    /// <summary>Runs one convergence case to its terminal state and reports whether it settled as expected.</summary>
    public async Task<bool> RunAsync(CaseRow row, CancellationToken ct)
    {
        Console.WriteLine($"case {row.Id}, seed {seed}");
        if (row.DroppedReason != null)
        {
            Console.WriteLine(row.DroppedReason);
            return false;
        }

        Check.Require(row.World == kind, row.Id);
        if (row.Random is { } family)
        {
            bool ran = true;
            foreach (var chosen in family.Seeds.DefaultIfEmpty(seed))
            {
                Console.WriteLine($"family {family.Family}, seed {chosen}");
                ran &= await RunOne(CaseGenerator.Generate(row, family.Family, chosen), chosen, ct);
            }
            return ran;
        }
        return await RunOne(row, seed, ct);
    }

    private async Task<bool> RunOne(CaseRow row, int caseSeed, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var pc = device(clock);
        if (!pc.CanRun(row)) return false;
        var execution = new Session(row, caseSeed, pc, clock, ct);
        try
        {
            await execution.Run();
            return true;
        }
        finally
        {
            await execution.Shutdown();
        }
    }
}
