using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

internal static class RunLogChecks
{
    internal static string[] ProcessLines(string root) {
        var file = Directory.GetFiles(ResourceNames.LogDirectory(root)).Single();
        using var reader = new StreamReader(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
        return reader.ReadToEnd().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries);
    }
    public static Task Run() => Check.All(
        new(nameof(FolderSaves), FolderSaves),
        new(nameof(ProcessLog), () => InFolder(ProcessLog)),
        new(nameof(Watch), () => InFolder(Watch)),
        new(nameof(RepairWhileDenied), RepairWhileDenied),
        new(nameof(AccountLine), () => InFolder(AccountLine)),
        new(nameof(Boundaries), () => InFolder(Boundaries)),
        new(nameof(CancelledRepair), () => InFolder(CancelledRepair)));

    internal static async Task InFolder(Func<string, Task> check)
    {
        var directory = Directory.CreateTempSubdirectory();
        try { await check(directory.FullName); } finally { directory.Delete(true); }
    }

    private static Task ProcessLog(string root)
    {
        var buffer = SettingsParser.Load().LogBufferCharacters;
        var sink = SyncShark.Host.Host.OpenAppLog(root,buffer);
        using ((IDisposable)sink) {
            sink.Result("start","ok"); new SyncShark.Host.DiagnosticLog().Line(LogLine.Of("Issue","provider","","","ok"));
            Check.Require(ReferenceEquals(sink,SyncShark.Host.Host.OpenAppLog(root,buffer)),"Service recreation replaced the process log");
            var only = Directory.GetFiles(ResourceNames.LogDirectory(root)).Single();
            Check.Require(ProcessLines(root).Length == 2 && Guid.TryParseExact(Path.GetFileNameWithoutExtension(only),"N",out _),"App and no-pair provider did not share one process log");
            LogFiles.Start("batch", "pair");
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, "page");
            LogFiles.Summary("batch", 2, 1);
            Check.Require(ProcessLines(root).Skip(2).Select(row => row[(row.IndexOf('\t') + 1)..]).SequenceEqual(new[] {
                "Issue\tbatch\t\tpair\tInProgress", "Issue\tNavigate\tpage\t\tRequested",
                "Issue\tbatch\t\tdone=2; failed=1; unknown=0; cancelled=0\tEnded" }), "Process log operation fields changed");
        }
        using (var next = LogFiles.OpenApp(root,buffer)) LogFiles.Result("start","ok");
        Check.Require(Directory.GetFiles(ResourceNames.LogDirectory(root)).Length==2,"New process reused a closed log");
        return Task.CompletedTask;
    }

    private static async Task FolderSaves()
    {
        foreach (var id in LogFilesChecks.PairIds)
            await FolderSave(id);
    }

    private static async Task FolderSave(string id)
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var pair = await f.AddPaused("Pair A", id: id);
        var api = new HostApi(f.Host, f.Commands);
        using var log = LogFiles.OpenApp(f.Folder.FullName);
        Task<ApiResult> Save(SetExclusion change) => api.Call("pair.setExclusion", change);
        var folder = new FolderStateChange("Drafts", FolderStateChange.NotSynced);
        var change = new AcceptRoots(pair.Id, "first-sync", Local: pair.LocalRoot, Rows: [folder]);
        var confirmed = await api.Call("pair.acceptRoots", change);
        Check.Require(confirmed is { Status: ApiResult.Refused, Reason: ApiResult.Stale }, "Expected a stale folder change");
        var beforePreview = ProcessLines(f.Folder.FullName);
        var preview = await api.Call("pair.acceptRoots", change with { Preview = true });
        Check.Require(preview is { Status: ApiResult.Refused, Reason: ApiResult.Stale }, "Expected a stale folder preview");
        var one = new SetExclusion(pair.Id, [folder]);
        var three = one with { Rows = [folder, folder with { Path = @"Other\Child" }, folder with { Path = "../outside" }],
            ExpectedRoots = pair.Roots! with { RemoteRootId = "id:before" } };
        Check.Require((await Save(three with { Preview = true })).Status == ApiResult.Refused, "Preview accepted different roots");
        Check.Require((await Save(three)).Refusal == TextKey.PairChangedDuringRequest, "Expected changed roots");
        var stale = await Save(one with { Rows = [folder with { Outcome = FolderStateOutcome.None }] });
        Check.Require(stale is { Status: ApiResult.Refused, Reason: ApiResult.Stale }, "Expected a stale outcome");
        await f.Host.Store!.Pairs.SetRulesAsync(pair.Id, r => r with { Removals = [new("Busy", Side.Remote)] }, default);
        var sentence = Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, "Busy"));
        var busy = await Save(one with { Rows = [folder with { Path = "Busy/Child" }] });
        Check.Require(busy.Status == ApiResult.Refused && busy.Reason == sentence, "Expected the removal sentence");
        Check.Require((await Save(one)).IsOk(), "Could not save the folder");
        var lines = ProcessLines(f.Folder.FullName).Select(line => line[(line.IndexOf('\t') + 1)..]).ToArray();
        Check.Require(beforePreview.Length == 1 && lines.SequenceEqual([
            "Issue\tPairAcceptRoots\t\tfirst-sync stale\trefused",
            "Issue\tPairSetExclusion\t\tConfirm; count=3; PairChangedDuringRequest\trefused",
            $"Issue\tPairSetExclusion\tDrafts\t{pair.Id}\tNotChanged",
            $"Issue\tPairSetExclusion\tOther/Child\t{pair.Id}\tNotChanged",
            $"Issue\tPairSetExclusion\t\t{pair.Id}\tNotChanged",
            "Issue\tPairSetExclusion\t\tConfirm; count=1; stale\trefused",
            $"Issue\tPairSetExclusion\tDrafts\t{pair.Id}\tNotChanged",
            $"Issue\tPairSetExclusion\t\tConfirm; count=1; {sentence}\trefused",
            $"Issue\tPairSetExclusion\tBusy/Child\t{pair.Id}\tNotChanged",
            $"Issue\tboth\tDrafts\t{pair.Id}\tstopSync",
            "Issue\tPairSetExclusion\t\tConfirm\tok"]), $"Folder Save log {id}: " + string.Join(" | ", lines));
    }

    private sealed class ProbeWriter(Func<bool> allowProbe) : StringWriter
    {
        private bool probe;
        public override void WriteLine(string? value) => probe = value?.Contains("\tWait\tActivity\t", StringComparison.Ordinal) == true;
        public override void Flush() { if (!probe || !allowProbe()) throw new UnauthorizedAccessException("private path"); }
    }

    private static async Task RepairWhileDenied()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await Loop.RepairChecks.Bound(pc, clock);
        await using var db = await Loop.RepairChecks.Stored(pc, pair, clock);
        bool allow = false; var settings = SettingsParser.Load();
        using var log = new RunLog(new LiveOutputChecks.BrokenFiles((_, _) => new ProbeWriter(() => allow)), "unused", settings.LogBufferCharacters);
        await using var volume = new Loop.PairLoopChecks.JournalFree(new SyncShark.Core.LocalFeed.VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { })
            { WalksEveryStart = false, Walks = 1 };
        var loop = new SyncShark.Core.Loop.PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((cloud, cloud)), settings, log, clock);
        using var stop = new CancellationTokenSource(Check.HangLimit); var running = loop.RunAsync(stop.Token);
        async Task<RunEvent?> WatchRetry()
        {
            var waiting = new LiveOutput().FollowAsync(log, () => { loop.RequestRepair(); return Task.CompletedTask; }, false,
                _ => Task.CompletedTask, settings, default, stop.Token);
            await Loop.RepairChecks.Until("retry of pending Repair", Task.CompletedTask, running, stop.Token, clock.AdvanceToNextTimer);
            return await waiting.WaitAsync(stop.Token);
        }
        try {
            await Loop.RepairChecks.Until("log denied before Repair", Task.CompletedTask, running, stop.Token, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            Check.Require(log.LastFailure is UnauthorizedAccessException && log.Snapshot.Position == 0, "An unflushed line advanced the boundary");
            Check.Require(await WatchRetry() is { Kind: RunEventKind.Wait, What: "PairLoop" } && volume.WholeWalks == 0,
                "The failed opening did not release the pending watcher");
            allow = true;
            Check.Require(await WatchRetry() is { SuccessfulRepairEnd: true } && volume.WholeWalks == 1 && log.Snapshot.Position > 0,
                "The successful probe ended the watcher instead of the requested scan");
        } finally { await Loop.RepairChecks.Stopped(running, stop); }
    }

    private static async Task Watch(string folder)
    {
        var path = Path.Combine(folder, "run.log");
        await File.WriteAllTextAsync(path, "existing\n");
        var initial = new FileInfo(path).Length;
        var files = new LogFiles();
        using var log = new RunLog(files, path, SettingsParser.Load().LogBufferCharacters);
        var fact = new RunEvent(RunEventKind.Stage, "sample", "résumé\t", "one\ntwo", "");
        long end = -1; RunEvent? observed = null;
        using var watch = log.Watch((item, offset) => { observed = item; end = offset; }, out long start);
        var line = LogLine.Of(fact.Kind.ToString(), fact.What, fact.Path, fact.Detail, fact.Outcome);
        log.Line(line);
        Check.Require(observed == fact && start == initial && end == new FileInfo(path).Length, "watch offsets must count appended UTF-8 bytes");
        int records = 0;
        await foreach (var row in files.ReadAsync(path, start, end, SettingsParser.Load().LogReadBufferBytes, default)) {
            var tab = row.Text?.IndexOf(LogLine.FieldSeparator) ?? -1;
            Check.Require(row.WellFormed && tab > 0 && RunEvent.Parse(row.Text![(tab+1)..]) == fact, "persisted event did not round trip");
            records++;
        }
        log.Line(LogLine.Of(nameof(RunEventKind.Stage),nameof(TextKey.StageRepair),"","",LogLine.InProgressOutcome));
        var full=log.Snapshot.Full!;
        DateTimeOffset? recorded=null;
        await foreach(var row in files.ReadAsync(path,full.Start,end,SettingsParser.Load().LogReadBufferBytes,default))
            if(RunEvent.TryParseStored(row.Text,out var at,out _)) recorded=at;
        Check.Require(recorded.HasValue && full.StartTime==recorded,"Live Repair must expose its recorded marker time");
        watch.Dispose(); observed = null; log.Line(line);
        Check.Require(records == 1 && observed == null, "unsubscribed watcher received another record");
    }

    // An empty log starts with its account, once: also when the file opens only at the first record, and never in a log that already has records.
    private static Task AccountLine(string folder)
    {
        var buffer = SettingsParser.Load().LogBufferCharacters;
        const string account = "connection-000000000000000000000000";
        var repair = LogLine.Of(nameof(RunEventKind.Stage),nameof(TextKey.StageRepair),"","",LogLine.InProgressOutcome);
        var opening = $"Stage\tLogAccount\t\t{account}\tEnded";
        static string[] Rows(string path) => [.. File.ReadAllLines(path).Select(row => row[(row.IndexOf('\t') + 1)..])];
        // Opens no file the first time, which is when the log is made.
        static ILogFiles Late() { var opens = 0; return new LiveOutputChecks.BrokenFiles((name, size) => ++opens == 1 ? throw new IOException() : new LogFiles().Open(name, size)); }
        foreach (var late in new[] { false, true })
        {
            var path = Path.Combine(folder, $"late-{late}.log"); long start;
            using (var log = new RunLog(late ? Late() : new LogFiles(), path, buffer, "", _ => { }, account)) {
                log.Line(repair);
                start = log.Snapshot.Full!.Start;
            }
            Check.Require(start == File.ReadAllText(path).IndexOf('\n') + 1, "The Repair does not start at its own line");
            using (var reopened = new RunLog(new LogFiles(), path, buffer, account: "another")) reopened.Line(repair);
            Check.Require(Rows(path).SequenceEqual([opening, repair, repair]), $"Opened late {late}: " + string.Join(" | ", Rows(path)));
        }
        var old = Path.Combine(folder, "old.log");
        using (var log = new RunLog(new LogFiles(), old, buffer)) log.Line(repair);
        using (var log = new RunLog(Late(), old, buffer, account: account)) log.Line(repair);
        Check.Require(Rows(old).SequenceEqual([repair, repair]), "A log that began without an account got one later");
        return Task.CompletedTask;
    }

    // A Repair the user cancelled is shown as cancelled, from the running log and from the stored one.
    private static async Task CancelledRepair(string folder)
    {
        var settings = SettingsParser.Load(); var files = new LogFiles(); var id = ResourceNames.NewId();
        RepairSpan? live;
        using (var log = new RunLog(files, files.Resolve(folder, "pair", id)!, settings.LogBufferCharacters, id, _ => { })) {
            log.Line(LogLine.Of(nameof(RunEventKind.Stage),nameof(TextKey.StageRepair),"",LogLine.Requested,LogLine.InProgressOutcome));
            log.Line(LogLine.Of(nameof(RunEventKind.Stage),nameof(TextKey.StageRepair),"",LogLine.Stopped,LogLine.EndedOutcome));
            live = log.Snapshot.Last;
        }
        var stored = (await RunReader.History(files, folder, "pair", settings.LogReadBufferBytes, default)).Latest;
        var pair = new PairDef("pair", "Pair A", "local", "/Pair", "fixture", "account", new([], []), null, null);
        foreach (var span in new[] { live, stored })
        {
            var shown = RunLineText.LastRepair(new(pair, false, null, 0, null, LastEndedFull: span, HistoryReadable: true));
            Check.Require(shown.Contains(ClientText.Get(ClientKey.RunOutcomeStopped)) && !shown.Contains(ClientText.Get(ClientKey.RunOutcomeFailed)), "A cancelled Repair is shown as: " + shown);
        }
    }

    // Session and Repair boundaries keep both triggers, starts, stop reasons and counts.
    private static async Task Boundaries(string folder)
    {
        var files = new LogFiles(); var path = Path.Combine(folder, "run.log");
        using var log = new RunLog(files, path, SettingsParser.Load().LogBufferCharacters);
        var boundaries=new List<RunHistory>();
        var boundaryOffset=log.Snapshot.Position;
        log.StartSession(false);
        log.Line(LogLine.Of(nameof(RunEventKind.Stage),nameof(TextKey.StageRepair),"",LogLine.Requested,LogLine.InProgressOutcome));
        log.Line(LogLine.Of("Issue",nameof(Op.Upload),"file","","Refused"));
        log.Line(LogLine.Effect(nameof(Op.Upload),"file","",nameof(Side.Remote),1));
        await Act.ActorChecks.WithPair(async (pair,scope,db,provider,bytes,digest) => {
            await db.Observed.ApplyRemoteAsync(pair.Id,[new("other",new(false,"id","rev",digest,bytes.Length,1))],null,default);
            provider.Open=(_,_)=>throw new IOException("interrupted");
            var actor = new SyncShark.Core.Act.Actor(pair,()=>scope,db.Observed,db.Base,Convergence.PcUser.Device(),provider,provider,
                SettingsParser.Load(),log,TimeProvider.System,()=>{});
            await actor.RunAsync([new(Op.Download,db.Pairs.Find(pair.Id,PathNames.Key("other"))!)],true,default);
        });
        log.Line(LogLine.Of(nameof(RunEventKind.Stage),nameof(TextKey.StageRepair),"","local=1; remote=1",LogLine.EndedOutcome));
        log.Line(LogLine.Effect(nameof(Op.Download),"file","",nameof(Side.Local),1));
        log.Line(LogLine.Effect(nameof(Op.DeleteRemote),"file","",nameof(Side.Remote),1));
        log.Line(LogLine.Effect(nameof(Op.MoveLocal),"file","",nameof(Side.Local),1));
        log.StopReason=RunHistory.Paused;log.FinishSession();
        await foreach(var row in files.ReadAsync(path,boundaryOffset,log.Snapshot.Position,SettingsParser.Load().LogReadBufferBytes,default))
            if(RunEvent.TryParseStored(row.Text,out _,out var item) && RunHistory.Read(item) is {} boundary) boundaries.Add(boundary);
        Check.Require(boundaries is [{Kind:RunHistory.AutoSync,Trigger:LogLine.Automatic,Outcome:RunHistory.Running},
            {Kind:RunHistory.Repair,Trigger:LogLine.Requested,Outcome:RunHistory.Running},
            {Kind:RunHistory.Repair,Outcome:RunHistory.Completed,Uploads:1,Failed:1},
            {Kind:RunHistory.AutoSync,Outcome:RunHistory.Paused,Uploads:1,Downloads:1,Deletions:1,Moves:1,Failed:1}] && boundaries[0].Start==boundaries[3].Start && boundaries[1].Start==boundaries[2].Start,
            "Run boundaries must retain both triggers, starts, stop reasons and counts");
    }
}
