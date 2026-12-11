using SyncShark.Core.Act;
using SyncShark.Dropbox;
using SyncShark.Host;
using Microsoft.Data.Sqlite;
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

    // Keep only what the row asserts: the expected effects plus one excess, matched notices and a repair flag.
    private sealed class BatchEvidence(ExpectedPair expected, bool walksEveryStart)
    {
        internal readonly List<(string, string, string, string)> Effects = [];
        internal readonly HashSet<ExpectedNotice> Notices = [];
        internal string? RejectedStage;
        internal bool DropboxListed;
        private string? stage;
        private bool refreshed, resuming;
        internal void Observe(string line)
        {
            var parts = line.Split(LogLine.FieldSeparator);
            lock (this) {
                // Where every session start walks the PC, the one automatic whole-pair walk after the engine's own refresh resumes the session; any other walk is a Repair.
                if (parts is ["Stage", nameof(Actor.Relist), ..]) refreshed = walksEveryStart;
                if (parts is ["Stage", nameof(TextKey.StageRepair), var range, var trigger, LogLine.InProgressOutcome])
                {
                    resuming = refreshed && range.Length == 0 && trigger == LogLine.Automatic;
                    stage = RejectedStage == null ? line : null;
                    if (stage != null) DropboxListed = false;
                    if (!resuming) RejectedStage ??= stage;
                    refreshed = false;
                }
                // The resuming walk is local only: a whole-pair Dropbox listing (a page or its failure) makes it a full Repair.
                if (stage != null && parts is [_, nameof(TextKey.StageDropboxPages) or nameof(TextKey.ReadDropboxFailed), var listedRange, ..]) {
                    DropboxListed = true;
                    if (resuming && listedRange.Length == 0) RejectedStage ??= stage;
                }
                if (parts[0] != "Effect") return;
                if (expected.Effects.Count != 0 && Effects.Count <= expected.Effects.Count) Effects.Add((parts[1], parts[2], parts[4], MoveOperation.IsMove(parts[1]) ? parts[3] : ""));
                // A note is its reason, then a tab and its argument; the log field escapes the tab (PairStore reads the same split).
                var reason = LogLine.TryUnescape(parts[3], out var note) ? note.Split('\t', 2)[0] : null;
                foreach (var notice in expected.Notices)
                    if (notice.Path == parts[2] && reason == notice.Cause.ToString()) Notices.Add(notice);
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

    public async Task RunAsync(CaseRow row, CancellationToken ct)
    {
        Console.WriteLine($"case {row.Id}, seed {seed}");
        if (row.DroppedReason != null)
        {
            Console.WriteLine(row.DroppedReason);
            return;
        }

        Check.Require(row.World == kind, row.Id);
        if (row.Random is { } family)
        {
            foreach (var chosen in family.Seeds.DefaultIfEmpty(seed))
            {
                Console.WriteLine($"family {family.Family}, seed {chosen}");
                await RunOne(CaseGenerator.Generate(row, family.Family, chosen), ct);
            }
        }
        else
            await RunOne(row, ct);
    }

    private async Task RunOne(CaseRow row, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var pc = device(clock);
        if (!pc.CanRun(row)) return;
        var execution = new Session(row, pc, clock, ct);
        try
        {
            await execution.Run();
        }
        finally
        {
            try { await execution.Shutdown(); } finally { execution.UnregisterFixture(); }
        }
    }
}
