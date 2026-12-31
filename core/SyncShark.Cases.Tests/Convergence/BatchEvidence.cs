using SyncShark.Cli.Shared;
using SyncShark.Core.Act;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>What a case keeps of its sync: transient notices, the moves and any Repair, not a transcript.</summary>
internal sealed class BatchEvidence(ExpectedPair expected, bool walksEveryStart)
{
    internal readonly List<ExpectedEffect> Moves = [];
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
            if (Enum.TryParse<Op>(item.What, out var op) && (expected.EveryEffect || op.IsMove()) && Enum.TryParse<Side>(item.Outcome, out var side))
                Moves.Add(op.IsMove() ? new(side, op, item.Detail, item.Path) : new(side, op, item.Path));
            var reason = item.Detail.Split('\t', 2)[0];
            foreach (var notice in expected.Notices)
                if (notice.Path == item.Path && reason == notice.Cause.ToString()) Notices.Add(notice);
        }
    }
}
