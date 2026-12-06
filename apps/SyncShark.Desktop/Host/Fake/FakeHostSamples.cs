using SyncShark.Cli.Shared;
using Op = SyncShark.Core.Contracts.Op;
using Side = SyncShark.Core.Contracts.Side;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>
/// Neutral sample data for the fake host: a nested pair, automatic exclusions, a failed run, a run whose lines
/// are no longer kept, and open notices. Every value here is demonstration data, not a product constant.
/// </summary>
internal static class FakeHostSamples
{
    internal static RunEvent RepairStart => new(RunEventKind.Stage, nameof(TextKey.StageRepair), "", "", LogLine.InProgressOutcome);
    internal static RunEvent RepairEnd => new(RunEventKind.Stage, nameof(TextKey.StageRepair), "", "dirtied=2; local=1; remote=1", LogLine.EndedOutcome);
    internal static RunEvent Listing(string outcome) => new(RunEventKind.Stage, nameof(TextKey.StageListing), "", "", outcome);
    internal static RunEvent Effect(Op operation, string path, Side side, string from = "") => new(RunEventKind.Effect, operation.ToString(), path, from, side.ToString());

    internal static FakeHostSample Create()
    {
        var pairs = new List<FakePairState>();
        var runs = new Dictionary<string, FakeRunState>(StringComparer.Ordinal);

        var design = new FakePairState(
            "pair-design", "Design assets", "acct-work", "Work account", @"C:\Sample\Studio\Design assets",
            "/Design assets", FirstSyncRule.NewestWins, SyncState.Watching, At(27, 8, 55));
        design.StoredExclusions.Add(new("ex-design-scratch", ExclusionSide.ThisPc,
            @"C:\Sample\Studio\Design assets\Scratch", ExclusionKind.Keep));
        design.StoredExclusions.Add(new("ex-design-refs", ExclusionSide.Dropbox,
            "/Design assets/References", ExclusionKind.Keep));
        design.IgnoreRules.Add(new(IgnoreRuleKind.FileExtension, ".tmp"));
        design.IgnoreRules.Add(new(IgnoreRuleKind.FolderName, "node_modules"));
        design.Notices.Add(new PairNotice("Design brief.pdf", "Both copies changed.", "Review the two versions."));
        AddRun(design, runs, CreateDesignAutoSync());
        AddRun(design, runs, CreateDesignRepair());
        pairs.Add(design);

        var archive = new FakePairState(
            "pair-archive", "Design assets / Archive", "acct-work", "Work account",
            @"C:\Sample\Studio\Design assets\Archive", "/Design assets/Archive",
            FirstSyncRule.NewestWins, SyncState.Watching, At(27, 8, 30));
        archive.IgnoreRules.Add(new(IgnoreRuleKind.FileName, "Thumbs.db"));
        AddRun(archive, runs, CreateArchiveAutoSync());
        pairs.Add(archive);

        var team = new FakePairState(
            "pair-team", "Team documents", "acct-work", "Work account", @"C:\Sample\Team documents",
            "/Team documents", FirstSyncRule.NewestWins, SyncState.NeedsAttention, At(26, 17, 40));
        team.StoredExclusions.Add(new("ex-team-old", ExclusionSide.ThisPc,
            @"C:\Sample\Team documents\Old drafts", ExclusionKind.Removing));
        team.StoredExclusions.Add(new("ex-team-shared", ExclusionSide.Dropbox,
            "/Team documents/Shared", ExclusionKind.Keep));
        team.IgnoreRules.Add(new(IgnoreRuleKind.FileNamePrefix, "~$"));
        team.Notices.Add(new PairNotice(
            "Team documents / notes",
            "A folder changed on this PC and in Dropbox. Repair is blocked until you choose a side.",
            "Run: syncshark notices --pair pair-team"));
        team.Notices.Add(new PairNotice(
            "Team documents / plan.txt",
            "Both copies changed.", "Run: syncshark notices --pair pair-team"));
        AddRun(team, runs, CreateTeamAutoSync());
        AddRun(team, runs, CreateTeamRepair());
        pairs.Add(team);

        var photos = new FakePairState(
            "pair-photos", "Photos", "acct-personal", "Personal account", @"C:\Sample\Photos", "/Photos",
            FirstSyncRule.NewestWins, SyncState.Off, null);
        photos.IsOn = false;
        photos.StoredExclusions.Add(new("ex-photos-screens", ExclusionSide.ThisPc,
            @"C:\Sample\Photos\Screenshots", ExclusionKind.Keep));
        photos.StoredExclusions.Add(new("ex-photos-originals", ExclusionSide.Dropbox,
            "/Photos/Originals", ExclusionKind.Removing));
        AddRun(photos, runs, CreatePhotosRepair());
        pairs.Add(photos);

        return new FakeHostSample(pairs, runs);
    }

    private static FakeRunState CreateDesignAutoSync()
    {
        var run = new FakeRunState("run-design-autosync", "pair-design", RunKind.AutoSync, At(27, 9, 0));
        run.Append(Listing(LogLine.InProgressOutcome));
        run.Append(Effect(Op.Upload, "Design brief.pdf", Side.Remote));
        run.Append(Effect(Op.Download, "Brand guide.pdf", Side.Local));
        run.Append(Effect(Op.DeleteLocal, "Draft.txt", Side.Local));
        run.Append(Effect(Op.MoveRemote, "Final/layout.svg", Side.Remote, "Draft/layout.svg"));
        run.Append(Listing(LogLine.EndedOutcome));
        run.End(RunOutcome.Completed, At(27, 9, 5));
        return run;
    }

    private static FakeRunState CreateDesignRepair()
    {
        var run = new FakeRunState("run-design-repair", "pair-design", RunKind.RepairRequested,
            At(27, 8, 40));
        run.Append(RepairStart);
        run.Append(RepairEnd);
        run.End(RunOutcome.Completed, At(27, 8, 55));
        return run;
    }

    private static FakeRunState CreateArchiveAutoSync()
    {
        var run = new FakeRunState("run-archive-autosync", "pair-archive", RunKind.AutoSync,
            At(27, 8, 20));
        run.Append(Effect(Op.Download, "Design brief.pdf", Side.Local));
        run.End(RunOutcome.Completed, At(27, 8, 30));
        return run;
    }

    private static FakeRunState CreateTeamAutoSync()
    {
        var run = new FakeRunState("run-team-autosync", "pair-team", RunKind.AutoSync, At(27, 8, 0));
        run.Append(new RunEvent(RunEventKind.Wait, "files/list_folder", "", "Too many requests", "Transient"));
        run.End(RunOutcome.Failed, At(27, 8, 2));
        return run;
    }

    private static FakeRunState CreateTeamRepair()
    {
        var run = new FakeRunState("run-team-repair", "pair-team", RunKind.RepairRequested,
            At(26, 17, 30));
        run.Append(RepairStart);
        run.Append(new RunEvent(RunEventKind.Stage, nameof(TextKey.StageRepair), "", "", nameof(RunEventKind.Failed)));
        run.End(RunOutcome.Failed, At(26, 17, 40));
        return run;
    }

    private static FakeRunState CreatePhotosRepair()
    {
        var run = new FakeRunState("run-photos-repair", "pair-photos", RunKind.RepairAutomatic,
            At(26, 12, 0));
        run.Append(RepairStart);
        run.Append(Effect(Op.Download, "Sample album.zip", Side.Local));
        run.Append(RepairEnd);
        run.End(RunOutcome.Completed, At(26, 12, 6));
        return run;
    }

    private static void AddRun(FakePairState pair, Dictionary<string, FakeRunState> runs, FakeRunState run)
    {
        runs[run.RunId] = run;
        pair.RunIds.Add(run.RunId);
        if (run.Kind != RunKind.AutoSync && run.EndedAt is { } ended &&
            (pair.LastRepairFinished is null || ended >= pair.LastRepairFinished))
        {
            pair.LastRepairFinished = ended;
        }
    }

    private static DateTimeOffset At(int day, int hour, int minute)
    {
        return DateTimeOffset.Now.Date.AddDays(day - 27).AddHours(hour).AddMinutes(minute);
    }
}
