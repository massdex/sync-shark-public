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
        new(nameof(ProcessLog), () => InFolder(ProcessLog)),
        new(nameof(Watch), () => InFolder(Watch)),
        new(nameof(Boundaries), () => InFolder(Boundaries)),
        new(nameof(CancelledRepair), () => InFolder(CancelledRepair)));

    private static async Task InFolder(Func<string, Task> check)
    {
        var directory = Directory.CreateTempSubdirectory();
        try { await check(directory.FullName); } finally { directory.Delete(true); }
    }

    private static Task ProcessLog(string root)
    {
        var buffer = SettingsParser.Load().LogBufferCharacters;
        var sink = SyncShark.Host.Host.OpenAppLog(root,buffer);
        using ((IDisposable)sink) {
            sink.Result("start","ok"); new SyncShark.Host.Host.DiagnosticLog().Line(LogLine.Of("Issue","provider","","","ok"));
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
        var stored = (await files.History(folder, "pair", settings.LogReadBufferBytes, default)).Latest;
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
