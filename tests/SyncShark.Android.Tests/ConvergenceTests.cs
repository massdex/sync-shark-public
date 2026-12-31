using System.Runtime.ExceptionServices;
using Android.App;
using Android.OS;
using Android.Runtime;
using SyncShark.Cases.Tests.Activity;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Cases.Tests.Store;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;
namespace SyncShark.Android.Tests;

/// <summary>Emulator instrumentation entry point; reports all independent failures and each excluded case.</summary>
[Instrumentation(Name = "runner.AndroidChecks", TargetPackage = "${applicationId}")]
public sealed class ConvergenceTests : Instrumentation
{
    public ConvergenceTests() { }
    public ConvergenceTests(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    private string? visualProfile;
    private bool liveSignIn;
    public override void OnCreate(Bundle? arguments) {
        base.OnCreate(arguments);
        visualProfile = arguments?.GetString("profile");
        liveSignIn = arguments?.GetString(nameof(SignInTests.SameAppReturn)) == "true";
        Start();
    }
    public override async void OnStart()
    {
        try {
            if (liveSignIn) {
                await SignInTests.SameAppReturn(TargetContext!);
                Finish(Result.Ok,new Bundle());
            } else if (visualProfile is {} profile) {
                await Task.Run(() => ReleaseVisualTests.Tour(this, profile));
                Finish(Result.Ok,new Bundle());
            } else await Task.Run(RunSuite);
        }
        catch (Exception e) { var error = new Bundle(); error.PutString("stream", liveSignIn ? nameof(SignInTests.SameAppReturn) : e.ToString()); Finish(Result.Canceled, error); }
    }

    /// <summary>Gives a failure on the main thread to the test that asked for the step. Left there, it would end the process and every test after it.</summary>
    public override void RunOnMainSync(Java.Lang.IRunnable? runner)
    {
        ExceptionDispatchInfo? failure = null;
        using var step = new Java.Lang.Runnable(() => {
            try { runner!.Run(); }
            catch (Exception e) { failure = ExceptionDispatchInfo.Capture(e); }
        });
        base.RunOnMainSync(step);
        failure?.Throw();
    }

    private async Task RunSuite()
    {
        var result = new Bundle();
        var summary = await SharedRows();
        await StorageCases();
        await EngineCases();
        await AppCases();
        foreach (var entry in skipped) global::Android.Util.Log.Info("SyncTests", "SKIP " + entry);
        foreach (var entry in failures) global::Android.Util.Log.Error("SyncTests", entry);
        // Android limits the size of this answer, so it names each failure; the stacks go to the log.
        result.PutString("stream", string.Join("\n", costs.Concat(skipped.Select(s => "SKIP " + s)).Append("Failures: " + failures.Count)
            .Concat(failures.Select(s => "FAIL " + s.Split('\n', 2)[0])).Prepend(summary)));
        Finish(failures.Count == 0 ? Result.Ok : Result.Canceled, result);
    }

    private readonly List<string> failures = [], skipped = [], costs = [];

    /// <summary>Runs one test; false when it failed, which is then in the list.</summary>
    internal async Task<bool> Run(string id, Func<Task> test)
    {
        global::Android.Util.Log.Info("SyncTests", "RUN " + id);
        try { await test().ConfigureAwait(false); return true; }
        catch (Exception e) { failures.Add(id + ": " + e); return false; }
    }

    /// <summary>Runs tests that share what one preparation makes. When it fails none of them runs, and each is in the list as skipped. <paramref name="clean"/> follows whatever failed.</summary>
    internal async Task Run(string id, Func<Task> prepare, Func<Task>? clean, params (string Id, Func<Task> Test)[] tests)
    {
        async Task<bool> Cleaned(string name, Func<Task> test)
        {
            bool passed = await Run(name, test);
            if (!passed && clean != null) await Run("clean-up after " + name, clean);
            return passed;
        }
        bool ready = await Cleaned(id, prepare);
        foreach (var (name, test) in tests)
            if (ready) await Cleaned(name, test);
            else skipped.Add($"{name}: not run, because this failed: {id}");
    }

    // Shared storage gives the new file the number of the deleted old/a, so the engine follows it as old/a, moved and edited. Both sides end as in the row.
    private static CaseRow OnSharedStorage(CaseRow row) => row.Id != "Folder.FolderRecreatedPc" ? row :
        row with { Expected = [row.Expected[0] with { Effects = [new(Side.Remote, Op.MoveRemote, "old/a", "old/w")] }] };

    // Shared storage compares names without their invisible characters (Linux fs/unicode, Default_Ignorable_Code_Point), so the two names
    // of these rows are one file there: it can neither hold both nor rename one to the other.
    private static string? OneName(CaseRow row) =>
        row.Id.StartsWith("InvisibleName.BesideLookalike", StringComparison.Ordinal) || row.Id.StartsWith("InvisibleName.Renamed", StringComparison.Ordinal) ? "one_name" : null;

    private async Task<string> SharedRows()
    {
        var rows = SyncShark.Cases.Tests.Convergence.Cases.Rows.Concat(CasesB.Rows).Concat(new[] { 2, 3, 4 }.SelectMany(cap => SyncShark.Cases.Tests.Convergence.Cases.FolderOperations().Select(row => row with { TurnSize = cap }))).Select(OnSharedStorage).ToArray();
        foreach (var row in rows)
        {
            if ((WindowsOnly.Reason(row) ?? OneName(row)) is { } reason) { skipped.Add(row.Id + ": " + reason); continue; }
            var caseId = $"{row.Id} cap={row.TurnSize?.ToString() ?? "default"}";
            await Run(caseId, () =>
                new World(row.World, 0, clock => new AndroidFixture(TargetContext!, clock, caseId)).RunAsync(row, CancellationToken.None));
        }
        int ran = rows.Length - skipped.Count;
        var summary = $"Shared rows: run={ran} passed={ran - failures.Count} skipped={skipped.Count} failed={failures.Count}";
        if (ran == 0) failures.Add("No shared rows ran");
        return summary;
    }

    private async Task StorageCases()
    {
        foreach (var local in new string?[] { "CAFE\u0301", "cafe\u0301", "caf\u00e9", null })
            await Run($"partial rejoin: {local ?? "Dropbox only"}", () => ObserverMoveTests.PartialRejoin(TargetContext!, "CAF\u00c9", local));
        await Run("case-only partial rejoin: exact C or proved absence", () => ObserverMoveTests.PartialRejoin(TargetContext!, "\ua7c0", "\ua7c1"));
        foreach (var full in new[] { false, true })
            await Run($"sibling downloads: full={full}", () => SiblingDownloadTests.SiblingDownloads(TargetContext!, full));
        await Run(nameof(LocalSafetyTests.FailedListing), () => LocalSafetyTests.FailedListing(TargetContext!));
        await Run(nameof(ObserverMoveTests.ScopedSpelling), () => ObserverMoveTests.ScopedSpelling(TargetContext!));
        foreach (var shared in new[] { true, false })
            await Run($"canonical names: shared={shared}", () => LocalNameTests.SpellingOnDisk(TargetContext!, shared));
        await Run("observer moves beside a busy sibling", () => ObserverMoveTests.SiblingsDuringMoves(TargetContext!));
        await Run("only a move leaves its name", () => ObserverMoveTests.OnlyMovesLeave(TargetContext!));
        await Run("observer move into fresh parent", () => ObserverMoveTests.MoveIntoNewOrRenamedParent(TargetContext!, renamed: false));
        await Run("observer move into renamed parent", () => ObserverMoveTests.MoveIntoNewOrRenamedParent(TargetContext!, renamed: true));
        await Run(nameof(ObserverMoveTests.ReplacedRoot), () => ObserverMoveTests.ReplacedRoot(TargetContext!));
        await Run(nameof(ObserverMoveTests.AttachedReader), () => ObserverMoveTests.AttachedReader(TargetContext!));
        await Run("observer restart during head", () => ObserverMoveTests.RestartDuringHead(TargetContext!));
        await Run("observer move outside watched root", () => ObserverMoveTests.MoveOutside(TargetContext!));
        await Run(nameof(ObserverMoveTimes), () => ObserverMoveTimes.Run(TargetContext!, costs.Add));
        foreach (var between in new[] { false, true })
            await Run($"own capitals rename in the queue: read between its steps={between}", () => ObserverMoveTests.OwnRenameRead(TargetContext!, between));
        foreach (var taken in Enum.GetValues<ObserverMoveTests.Taken>())
            await Run($"folder of an own capitals rename moved away: name taken={taken}", () => ObserverMoveTests.OwnRenameTakenOver(TargetContext!, taken));
        foreach (var twice in new[] { false, true })
            await Run($"own capitals rename in two pairs: twice={twice}", () => ObserverMoveTests.OwnRenameFollowed(TargetContext!, twice));
        await Run(nameof(ObserverMoveTests.OwnRenameDuringWalk), () => ObserverMoveTests.OwnRenameDuringWalk(TargetContext!));
        foreach (var fails in new[] { false, true })
            await Run($"own capitals rename is forgotten: reading fails={fails}", () => ObserverMoveTests.OwnRenameForgotten(TargetContext!, fails));
        await Run(nameof(ObserverMoveTests.LaterRenameKept), () => ObserverMoveTests.LaterRenameKept(TargetContext!));
        foreach (var (covers, capitals) in new[] { (false, false), (false, true), (true, false), (true, true) })
            await Run($"rename beside another pair's queue: has the folder={covers}, capitals={capitals}", () => ObserverMoveTests.OtherQueueRead(TargetContext!, covers, capitals));
        foreach (var change in Enum.GetValues<OverlapObserverTests.Change>())
            await Run("overlapping pairs: " + change, () => OverlapObserverTests.Run(TargetContext!, change));
        await Run(nameof(TestStorage.CheckLocalReads), () => TestStorage.CheckLocalReads(TargetContext!));
        foreach (var scenario in new[] { "place recycle log", "occupied target", "failed bin copy", "full bin", "changed upload", "replaced stage", "component bytes", "stage custody", "cut-off capitals rename", "long capitals rename", "bin makes room", "download larger than the bin", "failed keep leaves no entry", "restore makes no room from itself", "loss ends the walk", "range spelling", "range with a refused name", "unreadable range item", "unreadable range parent", "link for a file", "refused version" })
            await Run(scenario, async () => { using var disk = new TestStorage(TargetContext!); await LocalSafetyTests.Run(disk, TargetContext!, scenario); });
        await Run(nameof(PrivateBinTests.TouchedBelow), () => PrivateBinTests.TouchedBelow(this, costs.Add));
        foreach (var scenario in SelectedFilesTests.Scenarios)
            await Run(scenario, async () => { using var disk = new TestStorage(TargetContext!); await StageLimit.Run(scenario, ct => SelectedFilesTests.Run(disk, scenario, ct)); });
    }

    private async Task EngineCases()
    {
        await Run(nameof(ManySmallFilesTests), () => new ManySmallFilesTests().Run(TargetContext!, costs.Add));
        await Run("interrupted Save and Sync again", async () => { await using var world = new TestHost(TargetContext!); await FolderSettingsTests.InterruptedSave(world); });
        await Run("local delete observer trace", async () => { await using var world = new TestHost(TargetContext!); await ObserverTraceTests.Delete(world); });
        await Run("file arrival without departure", async () => { await using var world = new TestHost(TargetContext!); await ObserverTraceTests.ArrivalOnly(world); });
        await Run(nameof(ObserverTraceTests.LiteralName), async () => { await using var world = new TestHost(TargetContext!); await ObserverTraceTests.LiteralName(world); });
        await Run(nameof(ObserverLossTests.RefusedFolder), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.RefusedFolder(world); });
        await Run(nameof(ObserverLossTests.CapitalsWithoutWatchLeft), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.CapitalsWithoutWatchLeft(world); });
        await Run(nameof(ObserverLossTests.RefusedSaysWhy), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.RefusedSaysWhy(world); });
        foreach (var running in new[] { false, true })
            await Run($"folder renamed without a watch: running={running}", async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.RenamedWithoutWatch(world, running); });
        await Run(nameof(ObserverLossTests.RefusedRoot), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.RefusedRoot(world); });
        await Run(nameof(ObserverLossTests.RootWaitsForWatch), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.RootWaitsForWatch(world); });
        await Run(nameof(ObserverLossTests.ClosedQueue), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.ClosedQueue(world); });
        await Run(nameof(ObserverLossTests.MovedWithoutFacts), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.MovedWithoutFacts(world); });
        await Run(nameof(ObserverLossTests.RefusedFacts), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.RefusedFacts(world); });
        await Run(nameof(ObserverLossTests.UnprovedName), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.UnprovedName(world); });
        foreach (var rule in new IgnoreRule.KindName?[] { null, IgnoreRule.KindName.FileName, IgnoreRule.KindName.FolderName })
            await Run($"unknown folder loses its rights: ignore rule={rule}", async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.UnknownWithoutRights(world, rule); });
        foreach (var moved in Enum.GetValues<ObserverLossTests.MovedItem>())
            foreach (var running in new[] { false, true })
                await Run($"moved into a folder without a watch: {moved}, running={running}", async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.MovedIntoUnwatched(world, moved, running); });
        await Run("moved into a folder without a watch: only Retry", async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.MovedIntoUnwatched(world, ObserverLossTests.MovedItem.File, running: true, retry: true); });
        await Run(nameof(ObserverLossTests.ReplacedWithoutFacts), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.ReplacedWithoutFacts(world); });
        foreach (var above in new[] { false, true })
            await Run($"folder that syncs again cannot be scanned: folder above={above}", async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.RefusedRange(world, above); });
        foreach (var (differs, oneSide) in new[] { (OptionKeys.DropboxValue, FolderStateChange.Keep), (OptionKeys.DropboxValue, FolderStateChange.Match), (OptionKeys.DropboxValue, FolderStateChange.Respect), (OptionKeys.PcValue, FolderStateChange.Match) })
            await Run($"folder that syncs again gets no watch: differs={differs}, one side={oneSide}", async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.UnwatchedRange(world, differs, oneSide); });
        foreach (var bothSides in new[] { false, true })
            await Run($"folder that syncs again was read and closes again: edited on both sides={bothSides}", async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.ClosedAgain(world, bothSides); });
        await Run(nameof(ObserverLossTests.RefusedRangeRoot), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.RefusedRangeRoot(world); });
        await Run(nameof(ObserverLossTests.GoneWhileUnread), async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.GoneWhileUnread(world); });
        foreach (var arrival in new[] { false, true })
            await Run($"unread folder read again: arrival={arrival}", async () => { await using var world = new TestHost(TargetContext!); await ObserverLossTests.ReadAgain(world, arrival); });
        foreach (var folder in new[] { false, true })
        {
            await Run($"refused name: folder={folder}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.RefusedName(world, folder); });
            await Run($"refused name stops nothing: folder={folder}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.RefusedNameStopsNothing(world, folder); });
            await Run($"renamed to a refused name: folder={folder}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.RenamedToRefused(world, @"a\b", folder); });
        }
        await Run(nameof(LocalNameTests.RenamedAtNotice), async () => { await using var world = new TestHost(TargetContext!); await LocalNameTests.RenamedAtNotice(world); });
        await Run("renamed to a refused name that ends like an ignored one", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.RenamedToRefused(world, @"a\desktop.ini", folder: false); });
        foreach (var folder in new[] { true, false })
            foreach (var newFirst in new[] { true, false })
                foreach (var refused in new[] { false, true })
                    await Run($"renamed folder whose old name is taken: folder={folder}, new item first={newFirst}, refused={refused}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.OldNameTaken(world, folder, newFirst, refused); });
        foreach (var capitals in new[] { true, false })
            await Run($"renamed folder: capitals only={capitals}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.OnlyRenamed(world, capitals); });
        foreach (var onPhone in new[] { true, false })
            await Run($"renamed folder with a left-out item: on the phone={onPhone}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.RenamedWithLeftOut(world, onPhone); });
        for (var row = 0; row < ObserverMoveTests.IntoArrived.Length; row++)
            foreach (var folder in new[] { true, false })
                foreach (var (before, reversed) in Enum.GetValues<ObserverMoveTests.Before>().SelectMany(state => new[] { (state, false), (state, true) }))
                {
                    var moved = row;
                    await Run($"moved into an arrived folder: {ObserverMoveTests.IntoArrived[row].Name}, folder={folder}, {before}, reversed={reversed}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.MovedIntoArrived(world, moved, folder, before, reversed); });
                }
        foreach (var folder in new[] { true, false })
            await Run($"left-out item replaced while the service runs: folder={folder}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.ReplacedWhileRunning(world, folder); });
        foreach (var inDropbox in new[] { false, true })
            await Run($"left-out folder replaced while the app is closed: in Dropbox={inDropbox}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.ReplacedWhileClosed(world, inDropbox); });
        foreach (var folder in new[] { true, false })
            foreach (var synced in new[] { false, true })
            {
                await Run($"known folder at the old name of a left-out item: folder={folder}, synced once={synced}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.KnownFolderAtOldName(world, folder, synced); });
                foreach (var reversed in new[] { false, true })
                    await Run($"brought into a folder that is listed: folder={folder}, synced once={synced}, reversed={reversed}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.BroughtWhileListed(world, folder, synced, reversed); });
            }
        foreach (var folder in new[] { true, false })
            await Run($"left-out item at the old name of another one: folder={folder}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.LeftOutInTurn(world, folder); });
        await Run(nameof(ObserverMoveTests.BroughtWhileRunning), async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.BroughtWhileRunning(world); });
        foreach (var ruleMoves in new[] { false, true })
            await Run($"folder syncs again while a round is stored: exclusion moves={ruleMoves}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.SyncsAgainDuringRound(world, ruleMoves); });
        await Run("folder syncs again and a round moves an exclusion once the scan has its rules", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.SyncsAgainDuringRound(world, ruleMoves: true, scanOpen: true); });
        await Run(nameof(ObserverMoveTests.ChangedDuringScan), async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.ChangedDuringScan(world); });
        foreach (var place in new[] { "A", "Z" })
            await Run($"file moved into what replaced a left-out folder: {place}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.MovedIntoReplacement(world, place); });
        foreach (var first in new[] { true, false })
            foreach (var second in new[] { false, true })
            {
                await Run($"left-out item stays in a replaced folder: folder={first}, reversed={second}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.StayedInReplaced(world, first, second); });
                await Run($"known folder found at an old name: folder={first}, reported={second}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.FolderFoundAtOldName(world, first, second); });
                await Run($"folder at an old name cannot be watched: left out={first}, reversed={second}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.RefusedAtOldName(world, first, second); });
            }
        foreach (var folder in new[] { true, false })
            foreach (var wentAlong in new[] { false, true })
                await Run($"left-out item under a left-out folder that is replaced: folder={folder}, went along={wentAlong}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.StayedUnderLeftOut(world, folder, wentAlong); });
        foreach (var reversed in new[] { false, true })
            await Run($"left-out folder in what replaced another one: reversed={reversed}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.LeftOutInReplacement(world, reversed); });
        await Run(nameof(ObserverMoveTests.RenamedTogether), async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.RenamedTogether(world); });
        foreach (var folder in new[] { true, false })
            await Run($"new folder in parts: moved folder={folder}", async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.NewFolderInParts(world, folder); });
        await Run(nameof(ObserverMoveTests.MovedFromClosed), async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.MovedFromClosed(world); });
        await Run(nameof(ObserverMoveTests.RefusedNameUnread), async () => { await using var world = new TestHost(TargetContext!); await ObserverMoveTests.RefusedNameUnread(world); });
        await Run(nameof(ObserverSignalTests.RenamedBeforeLook), async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.RenamedBeforeLook(world); });
        foreach (var replaced in new[] { true, false })
            await Run($"file leaves a renamed folder that is listed: name taken={replaced}", async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.LeavesListedFolder(world, replaced); });
        foreach (var oneMore in new[] { true, false })
            await Run($"file leaves a listed folder with room for four reports: one more={oneMore}", async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.LeavesListedFolder(world, replaced: false, fourReports: true, oneMore); });
        foreach (var replaced in new[] { true, false })
            await Run($"new folder renamed before its listing: name taken={replaced}", async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.NewFolderRenamed(world, replaced); });
        foreach (var inFolder in new[] { true, false })
            await Run($"moved outside and back: in a folder={inFolder}", async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.BackFromOutside(world, inFolder); });
        await Run(nameof(ObserverSignalTests.MovedWhileScanned), async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.MovedWhileScanned(world); });
        await Run(nameof(ObserverSignalTests.LeftWhileScanned), async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.LeftWhileScanned(world); });
        foreach (var inRound in new[] { true, false })
            await Run($"second half of a folder's move comes later: in a round={inRound}", async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.SecondHalfMissing(world, inRound); });
        await Run(nameof(ObserverSignalTests.GoneByLaterLook), async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.GoneByLaterLook(world); });
        await Run(nameof(ObserverSignalTests.MovedAfterLook), async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.MovedAfterLook(world); });
        foreach (var row in Enumerable.Range(0, ObserverSignalTests.Waiting.Length))
            await Run("a round that may not read on: " + ObserverSignalTests.Waiting[row].Name, async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.WaitsUnlessFound(world, row); });
        foreach (var taken in new[] { true, false })
            await Run($"renamed folder with unsent files: name taken={taken}", async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.RenamedWithUnsent(world, taken); });
        await Run(nameof(ObserverSignalTests.RenamedWithHidden), async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.RenamedWithHidden(world); });
        foreach (var sent in new[] { true, false })
            await Run($"new folder with a moved item is renamed: moved in Dropbox before={sent}", async () => { await using var world = new TestHost(TargetContext!); await ObserverSignalTests.RenamedAgain(world, sent); });
        await Run("local rename observer trace", async () => { await using var world = new TestHost(TargetContext!); await ObserverTraceTests.Rename(world); });
        foreach (var boundary in Enum.GetValues<MovedFileDeleteTests.Boundary>())
            await Run("delete after cross-folder move: " + boundary, async () => {
                await MovedFileDeleteTests.Run(this, boundary);
            });
        await Run(nameof(StartupCursorTests.Remount), async () => { await using var world = new TestHost(TargetContext!); await StartupCursorTests.Remount(world); });
        foreach (var stopped in new[] { false, true })
            foreach (var change in new[] { "move", "replace", "delete" })
                await Run((stopped ? "stopped" : "attached") + " root: " + change, async () => {
                    await using var world = new TestHost(TargetContext!);
                    await StartupCursorTests.RootDeparture(this, world, change, stopped);
                });
        foreach (var interruption in new[] { "cursor", "root", "permission", "volume" })
            await Run("walk interrupted: " + interruption, async () => { await using var world = new TestHost(TargetContext!); await StartupCursorTests.Run(world, interruption); });
        foreach (var boundary in new[] { "walk", "download", "download-visible", "recycle", "record", CrashProbe.ByHand })
            await Run("kill " + boundary, () => CrashProbe.Restart(TargetContext!, boundary));
    }

    private async Task AppCases()
    {
        await Run(nameof(ScreensTests.Backend), () => ScreensTests.Backend(TargetContext!));
        await Run(nameof(OtherDevicesTests), () => { OtherDevicesTests.Run(); return Task.CompletedTask; });
        foreach (var outage in Enum.GetValues<HistoryFeedTests.Outage>())
            await Run("history follow: " + outage, () => HistoryFeedTests.Run(outage));
        await Run(nameof(ScanEndCases), async () => { await using var world = new TestHost(TargetContext!); await world.Open(); await ScanEndCases.Run(world.Store, world.Parent); });
        await Run(nameof(ActivityIndexCases.Replies), () => ActivityIndexTests.Run(TargetContext!, ActivityIndexCases.Replies));
        await Run(nameof(ActivityIndexCases.Identity), () => ActivityIndexTests.Run(TargetContext!, (folder, _) => { ActivityIndexCases.Identity(folder); return Task.CompletedTask; }));
        await Run(nameof(ActivityIndexCases.FailedCopy), () => ActivityIndexTests.Run(TargetContext!, ActivityIndexCases.FailedCopy));
        await Run(nameof(ActivityIndexTests.HostLifetime), async () => { await using var world = new TestHost(TargetContext!); await ActivityIndexTests.HostLifetime(world); });
        await Run(nameof(ActivityIndexCost.Misses), () => ActivityIndexTests.Run(TargetContext!, (folder, local) => ActivityIndexCost.Misses(folder, local, ActivityIndexTests.BytesRead, costs.Add)));
        await Run(nameof(ActivityIndexCost.Starts), () => ActivityIndexTests.Run(TargetContext!, (folder, local) => ActivityIndexCost.Starts(folder, local, ActivityIndexTests.BytesRead, costs.Add)));
        await Run(nameof(HomeHistoryReaderTests), HomeHistoryReaderTests.Run);
        await Run("Home live append", () => HomeHistoryReaderTests.Follow(outage: false));
        await Run("Home writer returns", () => HomeHistoryReaderTests.Follow(outage: true));
        await Run(nameof(ServiceTests.Network), () => ServiceTests.Network(TargetContext!));
        await Run(nameof(SignInTests.AttemptCorrelation), () => SignInTests.AttemptCorrelation(TargetContext!));
        await Run(nameof(SignInTests), () => SignInTests.Run(this));
        await Run(nameof(AndroidReleaseFeedTests), AndroidReleaseFeedTests.Run);
        await Run(nameof(UpdateCheckTests), () => UpdateCheckTests.Run(TargetContext!));
        await Run(nameof(UpdateDownloadTests), UpdateDownloadTests.Run);
        await Run(nameof(UpdateInstallTests), () => UpdateInstallTests.Run(this));
        await Run(nameof(UpdateInstallTests.Screen), () => UpdateInstallTests.Screen(this));
        await Run(nameof(UpdateTests.Reopen), () => UpdateTests.Reopen(TargetContext!));
        await Run(nameof(ServiceTests.MobileData), () => ServiceTests.MobileData(this));
        await Run(nameof(ServiceTests.Lifecycle), () => ServiceTests.Lifecycle(this));
        await Run(nameof(ServiceTests.Unsent), ServiceTests.Unsent);
        await Run(nameof(ServiceTests.FailedStart), () => ServiceTests.FailedStart(this, TargetContext!));
        await Run(nameof(ServiceTests.NotificationControls), () => ServiceTests.NotificationControls(this, TargetContext!));
        await Run(nameof(ServiceTests.RefusedResume), () => ServiceTests.RefusedResume(this, TargetContext!));
        await Run(nameof(ServiceTests.UnconfirmedPause), () => ServiceTests.UnconfirmedPause(this, TargetContext!));
        await Run(nameof(ServiceTests.LateReply), () => ServiceTests.LateReply(this, TargetContext!));
        await Run(nameof(ServiceTests.SavedIcons), () => ServiceTests.SavedIcons(this, TargetContext!));
        await Run("startup label: Off", () => ServiceTests.StartupLabel(this, TargetContext!, null, TrayState.Off));
        await Run("startup label: Refused", () => ServiceTests.StartupLabel(this, TargetContext!, "unreadable", TrayState.Refused));
        foreach (var count in new[] { 1, 2 })
            await Run($"status pages: pairs={count}", () => ServiceTests.StatusPages(count));
        await Run(nameof(ServiceRestartTests), () => ServiceRestartTests.Run(this));
    }
}
