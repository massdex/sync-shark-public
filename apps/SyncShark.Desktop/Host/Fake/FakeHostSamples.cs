using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>
/// Neutral sample data for the fake host: a nested pair, automatic exclusions, a failed run, a run whose lines
/// are no longer kept, and open notices. Every value here is demonstration data, not a product constant.
/// </summary>
internal static class FakeHostSamples
{
    internal static global::SyncShark.Cli.Shared.RunEvent RepairEnd => new global::SyncShark.Cli.Shared.RunEvent(global::SyncShark.Cli.Shared.RunEventKind.Stage,nameof(TextKey.StageRepair),"","dirtied=2; local=1; remote=1",LogLine.EndedOutcome);

    internal static FakeHostSample Create()
    {
        var pairs = new List<FakePairState>();
        var runs = new Dictionary<string, FakeRunState>(StringComparer.Ordinal);

        var design = new FakePairState(
            "pair-design", "Design assets", "acct-work", "Work account", @"C:\Sample\Studio\Design assets",
            "/Design assets", FirstSyncRule.NewestWins, SyncState.Watching, At(11, 27, 8, 55));
        design.StoredExclusions.Add(new("ex-design-scratch", ExclusionSide.ThisPc,
            @"C:\Sample\Studio\Design assets\Scratch", ExclusionKind.Keep));
        design.StoredExclusions.Add(new("ex-design-refs", ExclusionSide.Dropbox,
            "/Design assets/References", ExclusionKind.Keep));
        design.IgnoreRules.Add(new(IgnoreRuleKind.FileExtension, ".tmp"));
        design.IgnoreRules.Add(new(IgnoreRuleKind.FolderName, "node_modules"));
        AddRun(design, runs, CreateDesignAutoSync());
        AddRun(design, runs, CreateDesignRepair());
        pairs.Add(design);

        var archive = new FakePairState(
            "pair-archive", "Design assets / Archive", "acct-work", "Work account",
            @"C:\Sample\Studio\Design assets\Archive", "/Design assets/Archive",
            FirstSyncRule.NewestWins, SyncState.Watching, At(11, 27, 8, 30));
        archive.IgnoreRules.Add(new(IgnoreRuleKind.FileName, "Thumbs.db"));
        AddRun(archive, runs, CreateArchiveAutoSync());
        pairs.Add(archive);

        var team = new FakePairState(
            "pair-team", "Team documents", "acct-work", "Work account", @"C:\Sample\Team documents",
            "/Team documents", FirstSyncRule.NewestWins, SyncState.NeedsAttention, At(11, 26, 17, 40));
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
        var run = new FakeRunState("run-design-autosync", "pair-design", RunKind.AutoSync, At(11, 27, 9, 0));
        run.Append("AutoSync started");
        run.Append("Comparing 128 items");
        run.Append("uploaded Design brief.pdf", true);
        run.Append("downloaded Brand guide.pdf", true);
        run.Append("AutoSync finished: 2 files changed");
        run.End(RunOutcome.Completed, At(11, 27, 9, 5));
        return run;
    }

    private static FakeRunState CreateDesignRepair()
    {
        var run = new FakeRunState("run-design-repair", "pair-design", RunKind.RepairRequested,
            At(11, 27, 8, 40));
        run.Append("Repair started (asked for)");
        run.Append("Scanned 128 items");
        run.Append("No differences found");
        run.Append("Repair completed");
        run.End(RunOutcome.Completed, At(11, 27, 8, 55));
        return run;
    }

    private static FakeRunState CreateArchiveAutoSync()
    {
        var run = new FakeRunState("run-archive-autosync", "pair-archive", RunKind.AutoSync,
            At(11, 27, 8, 20));
        run.Append("AutoSync started");
        run.Append("No changes");
        run.Append("AutoSync finished");
        run.End(RunOutcome.Completed, At(11, 27, 8, 30));
        return run;
    }

    private static FakeRunState CreateTeamAutoSync()
    {
        var run = new FakeRunState("run-team-autosync", "pair-team", RunKind.AutoSync, At(11, 27, 8, 0));
        run.Append("AutoSync started");
        run.Append("Notice raised: a folder changed in both places");
        run.Append("conflict: notes.txt", true);
        run.Append("AutoSync failed at 1 notice");
        run.End(RunOutcome.Failed, At(11, 27, 8, 2));
        return run;
    }

    private static FakeRunState CreateTeamRepair()
    {
        var run = new FakeRunState("run-team-repair", "pair-team", RunKind.RepairRequested,
            At(11, 26, 17, 30));
        run.Append("Repair started (asked for)");
        run.Append("Scanned 96 items");
        run.Append("Repair failed: notice decision needed");
        run.End(RunOutcome.Failed, At(11, 26, 17, 40));
        run.LinesAvailable = false;
        return run;
    }

    private static FakeRunState CreatePhotosRepair()
    {
        var run = new FakeRunState("run-photos-repair", "pair-photos", RunKind.RepairAutomatic,
            At(11, 26, 12, 0));
        run.Append("Automatic Repair started");
        run.Append("Scanned 204 items");
        run.Append("downloaded Sample album.zip", true);
        run.Append("Repair completed");
        run.End(RunOutcome.Completed, At(11, 26, 12, 6));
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

    private static DateTimeOffset At(int month, int day, int hour, int minute)
    {
        return new DateTimeOffset(2026, month, day, hour, minute, 0, TimeSpan.Zero);
    }
}
