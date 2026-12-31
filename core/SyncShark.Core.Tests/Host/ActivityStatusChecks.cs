using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

internal static class ActivityStatusChecks
{
    /// <summary>A row names the item as the pair does, and words the device and counts as its client does.</summary>
    private static void RowWords() {
        RunLine Row(string op,string path)=>new(1,"p","log",null,new(RunEventKind.Effect,op,path,"","Local"));
        var colon=Row(nameof(Op.Download),"a:notes.txt");
        Check.Require(RunLineText.Title(colon,null)=="a:notes.txt" && RunLineText.FileName(colon)=="a:notes.txt","A name with a colon lost its first part in an activity row");
        foreach(var op in new[]{Op.PlaceOnline,Op.Keep,Op.Release})
            Check.Require(RunLineText.Subtitle(Row(op.ToString(),"a"),null,"phone","bin").Contains("phone"),"A shared text names a PC on another device: "+op);
        Check.Require(RunEventText.ActionText(new(RunEventKind.Effect,"ReconcilePin","a","","Failed"),"phone","bin").Contains("phone"),"A failed status update names a PC on another device");
        var pair=new PairInfo(new("p","Pair A","","","","a",new([],[]),null,null),false,null,null,null);
        var card=HomeActivityCard.From(new(PairActivityKind.Move,ItemCount:1234),pair,DateTimeOffset.UnixEpoch,"This PC","PC");
        Check.Require(card.Headline.Contains(1234.ToString("N0")),"A count of moved items has no thousands separator: "+card.Headline);
    }

    public static Task Run() {
        RowWords();
        return Check.Within("a pair's live activity reached its clients",LiveActivity);
    }

    private static async Task LiveActivity(CancellationToken ct) {
        using var pc=new Convergence.PcUser(); var path=pc.At("fixture.db"); var logs=pc.At("logs");
        string[] ids = [ResourceNames.NewId(), ResourceNames.NewId(), ResourceNames.NewId()];
        Array.Sort(ids,StringComparer.Ordinal);
        var pair=new PairDef(ids[0],"Pair A",Directory.CreateDirectory(pc.At("pair")).FullName,"/Pair","fixture","account",new([],[]),null,null);
        var entered=new TaskCompletionSource<PairActivitySlot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release=new ManualResetEventSlim();
        var host=new SyncShark.Host.Host(_=>{ entered.TrySetResult(PairActivitySlot.Current.Value!); release.Wait(ct); throw new OperationCanceledException(); }, Convergence.PcUser.Device(), HostContractChecks.Fixture.Observe) { PublishTopology = _=>{} };
        var db=await Db.OpenAsync(path,ct); host.Attach(db,null,path,logs,()=>{});
        try {
            // Start with no pairs: no volume trim or shell registration; launch just this disposable member.
            await host.StartAsync(ct); await db.Pairs.AddAsync(pair,ct); await host.Restart(pair.Id,ct);
            var slot=await HostWaits.FromPair(host,pair.Id,"the pair asked for its provider",entered.Task); var api=new HostApi(host,new Commands());
            Task<ApiResult> Call<T>(string method,T input,string? instance=null)=>api.Call(ApiWire.CallFrame(method,input,instance),ct);
            var hello=(HostInfo)(await Call("host.get",new Empty())).Value!;
            Task<ApiResult> Get(bool light)=>Call("pair.get",new PairId(pair.Id,light),hello.Instance);
            var fact=new PairActivityInfo(PairActivityKind.Upload,Side.Local,Side.Remote,"Dir/Item","Dir/Item",ItemCount:2,ItemIndex:1) {Reason=Text.Get(TextKey.ReasonAddRemote)};
            // A watch ends with the change it waits for; the wait on it has its own limit and name.
            Task<ApiResult> WatchFrom(long generation)=>api.Call(ApiWire.CallFrame("host.watch",new Watch(generation){FollowActivity=true},hello.Instance),ct);
            async Task<long> Generation() => ((HostInfo)(await Call("host.get",new Empty())).Value!).Generation;
            var held=WatchFrom(hello.Generation); Check.Require(!held.IsCompleted,"A current no-log watch must wait");
            using var upload=slot.Enter(fact);
            Check.Require((await HostWaits.Comes("a started operation woke the watch",held)).Value is Wake started && started.Generation>hello.Generation && started.LastStatusChange<=hello.Generation && started.LivePairs?[pair.Id] is {} live && live.Activity==fact && live.Phase==host.Progress(pair.Id)!.Phase.ToString(),"Operation start did not wake the held watch");
            var log=host.CurrentLog(pair.Id)!; var position=log.Snapshot.Position;
            var previous=PairActivitySlot.Current.Value;
            var generationBefore=await Generation();
            try {
                PairActivitySlot.Current.Value=slot;
                using var file=new PairActivitySlot.WorkingFile();
                file.Start(Op.Upload,"Dir/Item",total:20);
                file.Update(9);
                Check.Require(slot.Files is [{Done:9,Total:20}] && slot.Operation==fact && await Generation()==generationBefore,"File sampling changed the watched operation");
            } finally {PairActivitySlot.Current.Value=previous;}
            Check.Require(slot.Files.Length==0 && await Generation()==generationBefore,"File exit woke the host");
            var cursorOnly=new Watch(hello.Generation,pair.Id,log.Id,position){FollowActivity=false};
            var tail=host.Changes.Watch(cursorOnly,ct);
            Check.Require(!tail.IsCompleted,"Log watch reconnected on an activity-only change with no cursor movement");
            host.Changes.Changed();
            var coarseTail=host.Changes.Watch(cursorOnly,ct);
            Check.Require(!coarseTail.IsCompleted,"Log watch completed on a stale status generation");
            log.Line(LogLine.Of(nameof(RunEventKind.Stage),nameof(TextKey.StageRepair),"","",LogLine.EndedOutcome));
            Check.Require((await HostWaits.Comes("a log line woke the log watch",tail)).Position>position && (await HostWaits.Comes("a log line woke the second log watch",coarseTail)).Position==log.Snapshot.Position,"Log watch missed cursor advancement");
            await CheckLight(db,pair,host,logs,Get,fact);
            var cursor=await Generation();
            var list=(Page<PairInfo>)(await Call("pair.list",new PageFrom(),hello.Instance)).Value!;
            Check.Require(list.Items.Single().Activity==fact,"Pair list did not read the current operation");
            slot.Phase=new(PairActivityKind.Apply,PlannedChanges:2,ProcessedChanges:0);
            cursor=await Generation();
            held=WatchFrom(cursor);
            slot.Phase=slot.Phase! with {ProcessedChanges=0};
            Check.Require(!held.IsCompleted && await Generation()==cursor,"Identical progress woke the watch");
            slot.Phase=slot.Phase! with {ProcessedChanges=1};
            Check.Require((await HostWaits.Comes("a new count woke the watch",held)).Value is Wake progress && progress.Generation>cursor &&
                progress.LivePairs?[pair.Id].Activity== (fact with {PlannedChanges=2,ProcessedChanges=1}),"Count-only wake lost the transfer or its ordinal");
            cursor=await Generation();
            using var next=slot.Enter(new(PairActivityKind.Delete,WritePath:"Dir/Next") {IsFolder=true});
            upload.Dispose();
            Check.Require((await HostWaits.Comes("the operation behind an ended one reached the watch",WatchFrom(cursor))).Value is Wake revealed && revealed.Generation>cursor &&
                revealed.LivePairs?[pair.Id].Activity is {IsFolder:true,WritePath:"Dir/Next"} &&
                ((PairInfo)(await Get(true)).Value!).Activity is {IsFolder:true,WritePath:"Dir/Next"},"Transition between read and re-arm was lost");
            next.Dispose();
            var due=DateTimeOffset.UnixEpoch; slot.SetPhase(PairActivityKind.WaitForRetry,due:due);
            cursor=await Generation(); held=WatchFrom(cursor); slot.SetPhase(PairActivityKind.WaitForRetry,due:due);
            Check.Require(!held.IsCompleted && await Generation()==cursor,"Identical deadline woke the watch");
            slot.SetPhase(PairActivityKind.WaitForRetry,due:due.AddSeconds(1));
            Check.Require((await HostWaits.Comes("a changed deadline woke the watch",held)).Value is Wake retry && retry.Generation>cursor &&
                ((PairInfo)(await Get(true)).Value!).Activity?.RetryAtUtc==due.AddSeconds(1),"Changed deadline was not reported");
            cursor=await Generation(); slot.SetPhase(PairActivityKind.Compare); slot.SetPhase(PairActivityKind.Apply); slot.SetPhase(PairActivityKind.Idle);
            Check.Require((await HostWaits.Comes("the idle end of a burst reached the watch",WatchFrom(cursor))).Value is Wake idle && idle.Generation>cursor &&
                ((PairInfo)(await Get(true)).Value!).Activity?.Kind==PairActivityKind.Idle,"Unwatched burst lost terminal idle");
            // The watch is read after the scanned file's lease has ended, as a delayed Home delivery is.
            cursor=await Generation(); slot.Attempt=new(PairActivityKind.Starting,RepairFolder:"Dir"); slot.LocalReadToken++;
            using(slot.At(PairActivityKind.ReadLocal,"Dir/Scan")) {}
            Check.Require((await HostWaits.Comes("the scanned file reached the watch",WatchFrom(cursor))).Value is Wake scan && scan.LivePairs?[pair.Id].Activity?.ReadPath=="Dir/Scan","A delayed watch read lost the scanned file");
            slot.LocalReadToken=0; slot.Attempt=null;
            cursor=await Generation(); host.Changes.Changed(); var coarse=await Generation(); slot.SetPhase(PairActivityKind.Compare);
            Check.Require((await HostWaits.Comes("a status change before activity reached the watch",WatchFrom(cursor))).Value is Wake mixed && mixed.LastStatusChange==coarse && mixed.Generation>coarse && mixed.LivePairs==null,
                "Activity after a status change hid the mixed wake");
            await db.Pairs.AddAsync(pair with { Id=ids[1] },ct);
            await db.Pairs.AddAsync(pair with { Id=ids[2] },ct);
            await using (var rows=new PairReads(host).Pairs(new PageFrom(),ct).GetAsyncEnumerator()) {
                Check.Require(await rows.MoveNextAsync() && rows.Current.Item1==pair.Id,"Missing first status row");
                await db.Pairs.RemoveAsync(ids[1],ct);
                Check.Require(await rows.MoveNextAsync() && rows.Current.Item1==ids[2] && !await rows.MoveNextAsync(),"Removed pair interrupted or remained on the status page");
            }
            cursor=await Generation();
            await CheckBudget(db,pair,slot,Get);
            using var giant=slot.Enter(new(PairActivityKind.Upload,ReadPath:new string('a',PipeFrame.MaximumPayload)));
            var large=await HostWaits.Comes("an oversized activity reached the watch",WatchFrom(cursor));
            var framed=JsonSerializer.Deserialize<ApiResult>(ApiWire.ResultFrame(large).AsSpan(1),ApiExchange.Reply)!;
            Check.Require(large.Value is Wake {LivePairs:not null} original && ApiExchange.Optional<Wake>(framed) is {LivePairs:null} bounded &&
                bounded.Generation==original.Generation && bounded.LastStatusChange==original.LastStatusChange,"Oversize wake lost its paging fallback");
            // A pause ends the loop of the pair, not the first sync that is still being copied.
            var began=DateTimeOffset.UnixEpoch.AddDays(1);
            slot.Attempt=new(PairActivityKind.Starting,RepairStartedAtUtc:began);
            release.Set();
            await host.Pause(db.Pairs.Find(pair.Id)!,true,ct);
            Check.Require(host.LivePair(pair.Id).Activity==null,"A paused pair is told as live");
            await host.Pause(db.Pairs.Find(pair.Id)!,false,ct);
            PairActivityInfo? resumed=null;
            await HostWaits.Until(host,"the resumed pair had its activity",()=>(resumed=host.LivePair(pair.Id).Activity)!=null);
            Check.Require(resumed?.RepairStartedAtUtc==began,"The pause lost the start: "+resumed);
        } finally { var stopping=host.StopAsync(default); release.Set(); await HostWaits.Comes("the host stopped",stopping); }
    }

    private static async Task CheckLight(Db db,PairDef pair,SyncShark.Host.Host host,string logs,Func<bool,Task<ApiResult>> get,PairActivityInfo fact) {
        using var connection=db.Connect(); using var cmd=connection.Connection.CreateCommand();
        cmd.CommandText="SELECT sql FROM sqlite_schema WHERE name='notice'"; var notice=(string)cmd.ExecuteScalar()!;
        cmd.CommandText="DROP VIEW notice; DROP INDEX item_notice_reason"; cmd.ExecuteNonQuery();
        var light=(await get(true)).Value as PairInfo;
        Check.Require(light is {Running:true,CurrentLog:not null,Notices:null,LastSuccessfulFullEnd:null,HistoryReadable:false} &&
            light.CurrentLog==host.CurrentLog(pair.Id)?.Id && light.Activity==fact,"Definition-only read lost live facts or touched the unavailable notices view");
        Check.Require(!(await get(false)).IsOk(),"Full status did not use the notice count index");
        connection.Exec(SqlKey.NoticeReasonIndex);
        // A history scan during the light read would have cached an empty history before this completed Repair existed.
        var files=new LogFiles(); var end=DateTimeOffset.UnixEpoch;
        using(var log=files.Open(files.Resolve(logs,pair.Id,ResourceNames.NewId())!,host.Settings.LogBufferCharacters)) {
            log.WriteLine(end.AddMinutes(-1).ToString("O")+LogLine.FieldSeparator+LogLine.Of("Stage",nameof(TextKey.StageRepair),"","",LogLine.InProgressOutcome));
            log.WriteLine(end.ToString("O")+LogLine.FieldSeparator+LogLine.Of("Stage",nameof(TextKey.StageRepair),"","local=1; remote=1",LogLine.EndedOutcome));
        }
        Check.Require((await get(false)).Value is PairInfo full && full.Notices==0 && full.LastSuccessfulFullEnd==end && full.Activity==fact && full.CurrentLog==light!.CurrentLog,
            "Full status required notice detail rows, lost live facts or reused history from a light read");
        cmd.CommandText=notice; cmd.ExecuteNonQuery();
    }

    private static async Task CheckBudget(Db db,PairDef pair,PairActivitySlot slot,Func<bool,Task<ApiResult>> get) {
        var huge=new string('a',PipeFrame.MaximumPayload);
        using var download=slot.Enter(new(PairActivityKind.Download,Side.Remote,Side.Local,huge,huge));
        var result=await get(true); var trimmed=(PairInfo)result.Value!;
        PipeFrame.Validate(ApiWire.Frame(PipeFrame.Result,result));
        Check.Require(trimmed.Definition.Id==pair.Id && trimmed.Definition.Name==pair.Name,"Frame trimming lost the baseline pair");
        Check.Require(trimmed.Activity is {Kind:PairActivityKind.Download,ReadPath:null,WritePath:null},"Frame trimming did not remove just the optional paths");
        var empty=trimmed with {Activity=null,Definition=trimmed.Definition with {Name=""}};
        var envelope=new ApiResult(ApiResult.Ok,new Page<PairInfo>([empty],pair.Id));
        var name=huge[..(PipeFrame.MaximumPayload-(ApiWire.Frame(PipeFrame.Result,envelope).Length-1))];
        await db.Pairs.SetNameAsync(pair.Id,name,default);
        result=await get(true); PipeFrame.Validate(ApiWire.Frame(PipeFrame.Result,result));
        Check.Require(result.Value is PairInfo row && row.Definition.Id==pair.Id && row.Definition.Name==name && row.CurrentLog==trimmed.CurrentLog && row.Activity==null,
            "When only the baseline fits the row must survive without activity");
    }
}
