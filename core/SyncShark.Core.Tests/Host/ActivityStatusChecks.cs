using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class ActivityStatusChecks
{
    public static async Task Run() {
        using var pc=new Convergence.PcUser(); var path=pc.At("fixture.db"); var logs=pc.At("logs");
        var pair=new PairDef(ResourceNames.NewId(),"Pair A",true,Directory.CreateDirectory(pc.At("pair")).FullName,"/Pair","fixture","account",new([],[]),default,true,null,null);
        var entered=new TaskCompletionSource<PairActivitySlot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release=new ManualResetEventSlim(); using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var host=new SyncShark.Host.Host(_=>{ entered.TrySetResult(PairActivitySlot.Current.Value!); release.Wait(deadline.Token); throw new OperationCanceledException(); }) { PublishTopology = _=>{} };
        var db=await Db.OpenAsync(path,deadline.Token); host.Attach(db,null,path,logs,()=>{});
        try {
            // Start with no pairs: no volume trim or shell registration; launch just this disposable member.
            await host.StartAsync(deadline.Token); await db.Pairs.AddAsync(pair,deadline.Token); await host.Restart(pair.Id,deadline.Token);
            var slot=await entered.Task.WaitAsync(deadline.Token); var api=new HostApi(host,new Commands());
            Task<ApiResult> Call<T>(string method,T input,string? instance=null)=>api.Call(ApiWire.Frame(PipeFrame.Call,
                new ApiCall(ApiWire.Version,method,JsonSerializer.SerializeToElement(input,ApiWire.Json),instance)),deadline.Token);
            var hello=(HostInfo)(await Call("host.get",new Empty())).Value!;
            Task<ApiResult> Get(bool light)=>Call("pair.get",new PairId(pair.Id,light),hello.Instance);
            var fact=new PairActivityInfo(PairActivityKind.Upload,Side.Local,Side.Remote,"Dir/Item","Dir/Item");
            using var upload=slot.Enter(fact);
            await CheckLight(db,pair,host,logs,Get,fact);
            upload.Dispose();
            await CheckBudget(db,pair,slot,Get);
        } finally { var stopping=host.StopAsync(default); release.Set(); await stopping; }
    }

    private static async Task CheckLight(Db db,PairDef pair,SyncShark.Host.Host host,string logs,Func<bool,Task<ApiResult>> get,PairActivityInfo fact) {
        using var connection=db.Connect(); using var cmd=connection.Connection.CreateCommand();
        cmd.CommandText="SELECT sql FROM sqlite_schema WHERE name='notice'"; var notice=(string)cmd.ExecuteScalar()!;
        cmd.CommandText="DROP VIEW notice"; cmd.ExecuteNonQuery();
        var light=(await get(true)).Value as PairInfo;
        Check.Require(light is {Running:true,CurrentLog:not null,Notices:null,LastSuccessfulFullEnd:null,HistoryReadable:false} &&
            light.CurrentLog==host.CurrentLog(pair.Id)?.Id && light.Activity==fact,"Definition-only read lost live facts or touched the unavailable notices view");
        Check.Require(!(await get(false)).IsOk(),"Unavailable notices did not distinguish a full read");
        cmd.CommandText=notice; cmd.ExecuteNonQuery();
        // A history scan during the light read would have cached an empty history before this completed Repair existed.
        var files=new LogFiles(); var end=DateTimeOffset.UnixEpoch;
        using(var log=files.Open(files.Resolve(logs,pair.Id,ResourceNames.NewId())!,host.Settings.LogBufferCharacters)) {
            log.WriteLine(end.AddMinutes(-1).ToString("O")+LogLine.FieldSeparator+LogLine.Of("Stage",nameof(TextKey.StageRepair),"","",LogLine.InProgressOutcome));
            log.WriteLine(end.ToString("O")+LogLine.FieldSeparator+LogLine.Of("Stage",nameof(TextKey.StageRepair),"","local=1; remote=1",LogLine.EndedOutcome));
        }
        Check.Require((await get(false)).Value is PairInfo full && full.Notices==0 && full.LastSuccessfulFullEnd==end && full.Activity==fact && full.CurrentLog==light!.CurrentLog,
            "Light read populated history or full read lost the live member");
    }

    private static async Task CheckBudget(Db db,PairDef pair,PairActivitySlot slot,Func<bool,Task<ApiResult>> get) {
        var huge=new string('a',PipeFrame.MaximumPayload);
        using var download=slot.Enter(new(PairActivityKind.Download,Side.Remote,Side.Local,huge,huge));
        var result=await get(true); var trimmed=(PairInfo)result.Value!;
        PipeFrame.Validate(ApiWire.Frame(PipeFrame.Result,result));
        Check.Require(trimmed.Definition.Id==pair.Id && trimmed.Definition.Name==pair.Name,"Frame trimming lost the baseline pair");
        Check.Require(trimmed.Activity is {Kind:PairActivityKind.Download,ReadPath:null,WritePath:null},"Frame trimming did not remove just the optional paths");
        var empty=trimmed with {Activity=null,Definition=pair with {Name=""}};
        var envelope=new ApiResult(ApiResult.Ok,new Page<PairInfo>([empty],pair.Id));
        var name=huge[..(PipeFrame.MaximumPayload-(ApiWire.Frame(PipeFrame.Result,envelope).Length-1))];
        await db.Pairs.SetNameAsync(pair.Id,name,default);
        result=await get(true); PipeFrame.Validate(ApiWire.Frame(PipeFrame.Result,result));
        Check.Require(result.Value is PairInfo row && row.Definition.Id==pair.Id && row.Definition.Name==name && row.CurrentLog==trimmed.CurrentLog && row.Activity==null,
            "When only the baseline fits the row must survive without activity");
    }
}
