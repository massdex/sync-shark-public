using IgnoreRuleKind = SyncShark.Core.Contracts.IgnoreRule.KindName;
using LogLine = SyncShark.Core.Contracts.LogLine;
using PairDef = SyncShark.Core.Contracts.PairDef;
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
    internal static RunEvent Listing(string outcome) => new(RunEventKind.Stage, nameof(TextKey.StageDropboxPages), "", "", outcome);
    internal static RunEvent Effect(Op operation, string path, Side side, string from = "") => new(RunEventKind.Effect, operation.ToString(), path, from, side.ToString());

    internal static FakeHostSample Create()
    {
        var bothChanged = FakeStrings.Get("SampleBothChanged");
        var folderChanged = FakeStrings.Get("SampleFolderChanged");
        return new(
        [
            (Pair("pair-design", FakeStrings.Get("SampleDesignName"), "acct-work", FakeStrings.Get("SampleDesignLocal"), FakeStrings.Get("SampleDesignRemote"),
                    [new(FakeStrings.Get("SampleScratchFolder")), new(FakeStrings.Get("SampleReferencesFolder"))],
                    [new(IgnoreRuleKind.FileExtension, FakeStrings.Get("SampleTempExtension")), new(IgnoreRuleKind.FolderName, FakeStrings.Get("SampleNodeModulesFolder"))], problem: bothChanged),
                FakeStrings.Get("SampleWorkAccount"),
                [Notice(FakeStrings.Get("SampleDesignBrief"), bothChanged, FakeStrings.Get("SampleReviewVersions")), Refusal()]),
            (Pair("pair-archive", FakeStrings.Get("SampleArchiveName"), "acct-work", FakeStrings.Get("SampleArchiveLocal"),
                    FakeStrings.Get("SampleArchiveRemote"), [], [new(IgnoreRuleKind.FileName, FakeStrings.Get("SampleThumbsDbFile"))]),
                FakeStrings.Get("SampleWorkAccount"), []),
            (Pair("pair-team", FakeStrings.Get("SampleTeamName"), "acct-work", FakeStrings.Get("SampleTeamLocal"), FakeStrings.Get("SampleTeamRemote"),
                    [new(FakeStrings.Get("SampleSharedFolder"))], [new(IgnoreRuleKind.FileNamePrefix, FakeStrings.Get("SampleOfficeTempPrefix"))], problem: folderChanged),
                FakeStrings.Get("SampleWorkAccount"),
                [Notice(FakeStrings.Get("SampleTeamNotes"), folderChanged, FakeStrings.Get("SampleNoticesFix")),
                    Notice(FakeStrings.Get("SampleTeamPlan"), bothChanged, FakeStrings.Get("SampleNoticesFix")), Refusal()]),
            (Pair("pair-photos", FakeStrings.Get("SamplePhotosName"), "acct-personal", FakeStrings.Get("SamplePhotosLocal"), FakeStrings.Get("SamplePhotosRemote"),
                    [new(FakeStrings.Get("SampleScreenshotsFolder"))], [], paused: true),
                FakeStrings.Get("SamplePersonalAccount"), []),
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

    // What the host sends for both sample reasons.
    private static readonly string[] RetryExclude = [NoticeOffer.Retry, NoticeOffer.Exclude, NoticeOffer.Ignore, NoticeOffer.Mute];

    private static ItemInfo Notice(string path, string reason, string fix) =>
        new(path, nameof(TextKey.FailKindDiffers), reason + Environment.NewLine + fix, Actions: RetryExclude);

    // A refused deletion whose version can be deleted, shown beside each pair's other notices.
    private static ItemInfo Refusal()
    {
        var path = FakeStrings.Get("SampleRefusalPath");
        var version = Guid.NewGuid().ToString("N");
        return new(path, nameof(TextKey.RecycleUnavailable), FakeStrings.Get("RecycleUnavailable").Replace("{Path}", path),
            Actions: [.. RetryExclude, NoticeOffer.DeleteRefusedVersion], Version: version);
    }

    private static FakeRunState CreateDesignAutoSync()
    {
        var run = new FakeRunState("run-design-autosync", "pair-design", RunHistory.AutoSync, LogLine.Automatic, At(27, 9, 0));
        run.Append(Listing(LogLine.InProgressOutcome));
        run.Append(Effect(Op.Upload, FakeStrings.Get("SampleDesignBrief"), Side.Remote));
        run.Append(Effect(Op.Download, FakeStrings.Get("SampleBrandGuide"), Side.Local));
        run.Append(Effect(Op.DeleteLocal, FakeStrings.Get("SampleDraftFile"), Side.Local));
        run.Append(Effect(Op.MoveRemote, FakeStrings.Get("SampleLayoutTarget"), Side.Remote, FakeStrings.Get("SampleLayoutSource")));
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
        run.Append(Effect(Op.Download, FakeStrings.Get("SampleDesignBrief"), Side.Local));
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
        run.Append(Effect(Op.Download, FakeStrings.Get("SampleAlbum"), Side.Local));
        run.Append(RepairEnd);
        run.End(RunHistory.Completed, At(26, 12, 6));
        return run;
    }

    private static DateTimeOffset At(int day, int hour, int minute)
    {
        return DateTimeOffset.Now.Date.AddDays(day - 27).AddHours(hour).AddMinutes(minute);
    }
}
