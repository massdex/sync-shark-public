using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using SyncShark.Dropbox;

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
        var bothChanged = FakeStrings.Get("SampleBothChanged");
        var folderChanged = FakeStrings.Get("SampleFolderChanged");
        return new(
        [
            (Pair("pair-design", "Design assets", "acct-work", @"C:\Sample\Studio\Design assets", "/Design assets",
                    [new("Scratch"), new("References")],
                    [new(IgnoreRuleKind.FileExtension, ".tmp"), new(IgnoreRuleKind.FolderName, "node_modules")], problem: bothChanged),
                "Work account",
                [Notice("Design brief.pdf", bothChanged, FakeStrings.Get("SampleReviewVersions")), Refusal()]),
            (Pair("pair-archive", "Design assets / Archive", "acct-work", @"C:\Sample\Studio\Design assets\Archive",
                    "/Design assets/Archive", [], [new(IgnoreRuleKind.FileName, "Thumbs.db")]),
                "Work account", []),
            (Pair("pair-team", "Team documents", "acct-work", @"C:\Sample\Team documents", "/Team documents",
                    [new("Shared")], [new(IgnoreRuleKind.FileNamePrefix, "~$")], problem: folderChanged),
                "Work account",
                [Notice("Team documents / notes", folderChanged, FakeStrings.Get("SampleNoticesFix")),
                    Notice("Team documents / plan.txt", bothChanged, FakeStrings.Get("SampleNoticesFix")), Refusal()]),
            (Pair("pair-photos", "Photos", "acct-personal", @"C:\Sample\Photos", "/Photos",
                    [new("Screenshots")], [], paused: true),
                "Personal account", []),
        ],
        [CreateDesignAutoSync(), CreateDesignRepair(), CreateArchiveAutoSync(), CreateTeamAutoSync(), CreateTeamRepair(), CreatePhotosRepair()]);
    }

    private static PairInfo Pair(string id, string name, string account, string local, string remote,
        Exclusion[] exclusions, IgnoreRule[] ignores, bool paused = false, string? problem = null)
    {
        var definition = new PairDef(id, name, local, remote, DropboxProtocol.ProviderId, account,
            new(exclusions, ignores, Paused: paused, FirstSyncs: [new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes)]),
            null, problem);
        return new(definition, !paused, null, 0, null, HistoryReadable: true, ProblemText: problem);
    }

    private static ItemInfo Notice(string path, string reason, string fix) =>
        new(path, Text: reason + Environment.NewLine + fix, Actions: [NoticeOffer.Retry, NoticeOffer.Ignore]);

    // A refused deletion whose version can be deleted, shown beside each pair's other notices.
    private static ItemInfo Refusal()
    {
        var path = FakeStrings.Get("SampleRefusalPath");
        return new(path, Text: FakeStrings.Get("RecycleUnavailable").Replace("{Path}", path),
            Actions: [NoticeOffer.Retry, NoticeOffer.Ignore, NoticeOffer.DeleteRefusedVersion], Version: Guid.NewGuid().ToString("N"));
    }

    private static FakeRunState CreateDesignAutoSync()
    {
        var run = new FakeRunState("run-design-autosync", "pair-design", RunHistory.AutoSync, LogLine.Automatic, At(27, 9, 0));
        run.Append(Listing(LogLine.InProgressOutcome));
        run.Append(Effect(Op.Upload, "Design brief.pdf", Side.Remote));
        run.Append(Effect(Op.Download, "Brand guide.pdf", Side.Local));
        run.Append(Effect(Op.DeleteLocal, "Draft.txt", Side.Local));
        run.Append(Effect(Op.MoveRemote, "Final/layout.svg", Side.Remote, "Draft/layout.svg"));
        run.Append(Listing(LogLine.EndedOutcome));
        run.End(RunHistory.Completed, At(27, 9, 5));
        return run;
    }

    private static FakeRunState CreateDesignRepair()
    {
        var run = new FakeRunState("run-design-repair", "pair-design", RunHistory.Repair, LogLine.Requested,
            At(27, 8, 40));
        run.Append(RepairStart);
        run.Append(RepairEnd);
        run.End(RunHistory.Completed, At(27, 8, 55));
        return run;
    }

    private static FakeRunState CreateArchiveAutoSync()
    {
        var run = new FakeRunState("run-archive-autosync", "pair-archive", RunHistory.AutoSync, LogLine.Automatic,
            At(27, 8, 20));
        run.Append(Effect(Op.Download, "Design brief.pdf", Side.Local));
        run.End(RunHistory.Completed, At(27, 8, 30));
        return run;
    }

    private static FakeRunState CreateTeamAutoSync()
    {
        var run = new FakeRunState("run-team-autosync", "pair-team", RunHistory.AutoSync, LogLine.Automatic, At(27, 8, 0));
        run.Append(new RunEvent(RunEventKind.Wait, DropboxProtocol.ListFolder, "", FakeStrings.Get("SampleRateLimited"), "Transient"));
        run.End(RunHistory.Failure, At(27, 8, 2));
        return run;
    }

    private static FakeRunState CreateTeamRepair()
    {
        var run = new FakeRunState("run-team-repair", "pair-team", RunHistory.Repair, LogLine.Requested,
            At(26, 17, 30));
        run.Append(RepairStart);
        run.Append(new RunEvent(RunEventKind.Stage, nameof(TextKey.StageRepair), "", "", nameof(RunEventKind.Failed)));
        run.End(RunHistory.Failure, At(26, 17, 40));
        return run;
    }

    private static FakeRunState CreatePhotosRepair()
    {
        var run = new FakeRunState("run-photos-repair", "pair-photos", RunHistory.Repair, LogLine.Automatic,
            At(26, 12, 0));
        run.Append(RepairStart);
        run.Append(Effect(Op.Download, "Sample album.zip", Side.Local));
        run.Append(RepairEnd);
        run.End(RunHistory.Completed, At(26, 12, 6));
        return run;
    }

    private static DateTimeOffset At(int day, int hour, int minute)
    {
        return DateTimeOffset.Now.Date.AddDays(day - 27).AddHours(hour).AddMinutes(minute);
    }
}
