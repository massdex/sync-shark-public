using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class EffectSizeChecks
{
    // One read buffer of path per line, and just enough such lines that one reply frame cannot hold them.
    private static readonly string Wide = new('x',SettingsParser.Load().LogReadBufferBytes);
    private static readonly int PastOneReply = PipeFrame.MaximumPayload/Wide.Length+1;

    public static async Task Run()
    {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var id = ResourceNames.NewId();
            var path = new LogFiles().Resolve(folder.FullName,"pair",id)!;
            using (var log = new RunLog(new LogFiles(),path,SettingsParser.Load().LogBufferCharacters)) {
                log.Line("Effect\tUpload\told\t\tRemote");
                foreach (var size in new long?[] { null, -1, 0, 5_000_000_000 })
                    log.Line(LogLine.Effect("Upload","sample","","Remote",size));
            }
            var host = new SyncShark.Host.Host(_ => throw new InvalidOperationException()) { PublishTopology = _ => { } };
            host.Attach(null,null,"",folder.FullName,()=>{});
            foreach (var closed in new[] { 1, 2 }) await HistoryWindow(host,folder.FullName,closed);
            var stamp=DateTimeOffset.UtcNow;
            var earlier=stamp.AddDays(-2);
            var completed=new RunHistory(RunHistory.Repair,LogLine.Automatic,earlier,RunHistory.Completed);
            var runId=ResourceNames.NewId();var runPath=new LogFiles().Resolve(folder.FullName,"pair",runId)!;
            File.WriteAllLines(runPath,[earlier.ToString("O")+LogLine.FieldSeparator+(completed with {Outcome=RunHistory.Running}).Line(),stamp.ToString("O")+LogLine.FieldSeparator+completed.Line()]);
            var overlapping=await host.RunReader.Lines(new("pair",runId,Since:stamp.AddDays(-1),Until:stamp.AddHours(-1),RunWindow:true),default);
            Check.Require(overlapping.Value is LinePage {Items:[var only]} && RunHistory.Read(only.Event)==completed,"Closed run spanning the entire period was missed or duplicated");
            var result = await host.RunReader.Lines(new("pair",id,ShowFiles:true),default);
            Check.Require(result is { Status: "ok", Value: LinePage { Items: [ { Event.Size:null }, { Event.Size:null },
                { Event.Size:null }, { Event.Size:0 }, { Event.Size:5_000_000_000 } ], Next:null } }, "retained Effect sizes changed");
            var rows = JsonSerializer.SerializeToElement((LinePage)result.Value!,ApiWire.Json).GetProperty("items");
            Check.Require(!rows[0].GetProperty("event").TryGetProperty("size",out _) &&
                rows[3].GetProperty("event").GetProperty("size").GetInt64() == 0, "wire size must distinguish absent from zero");
            using (var log=new RunLog(new LogFiles(),path,SettingsParser.Load().LogBufferCharacters)) {
                for(int i=0;i<PastOneReply;i++) log.Line(LogLine.Effect("Upload",Wide+i,"","Remote",i));
            }
            long position=0;long? cut=null; int count=0,pages=0;
            while(true) {
                var reply=await host.RunReader.Lines(new("pair",id,position,ShowFiles:true,End:cut),default);
                var page=(LinePage)reply.Value!;
                var bytes=ApiWire.Frame(PipeFrame.Result,reply).Length-1;
                Check.Require(reply.IsOk() && bytes<=PipeFrame.MaximumPayload && page.Position>position,"page exceeded wire limit or stalled");
                if(pages++==0) {
                    Check.Require(page.Position>SettingsParser.Load().LogReadBufferBytes*2 && page.End==new FileInfo(path).Length,"missing snapshot boundary");
                    cut=page.End;using var append=new RunLog(new LogFiles(),path,SettingsParser.Load().LogBufferCharacters);
                    append.Line(LogLine.Effect("Upload","appended","","Remote",1));
                }
                count+=page.Items.Count; if(page.Next is not {} next) break; position=next;
            }
            Check.Require(pages>1 && count==PastOneReply+5,"lost continuation rows");
            await ScopedHistory(host,folder.FullName);
        } finally { folder.Delete(true); }
    }

    private static async Task ScopedHistory(SyncShark.Host.Host host,string folder)
    {
        var log=ResourceNames.NewId();var path=new LogFiles().Resolve(folder,"pair",log)!;
        using(var writer=new RunLog(new LogFiles(),path,SettingsParser.Load().LogBufferCharacters)) {
            for(int i=0;i<PastOneReply;i++) writer.Line(LogLine.Effect("Upload","Projects-old/"+Wide,"","Remote",i));
            foreach(var dest in new[]{"Projects","projects/File","Projects/File/child"}) writer.Line(LogLine.Effect("Upload",dest,"","Remote",1));
        }
        foreach(var scope in new HistoryPath?[]{null,new("Projects",true),new("PROJECTS/file",false),new("missing",true)}) {
            long position=0;int pages=0,rows=0;
            while(true) {
                var reply=await host.RunReader.Lines(new("pair",log,position,ShowFiles:true,Scope:scope),default);
                var page=(LinePage)reply.Value!;pages++;rows+=page.Items.Count;
                if(page.Next is not {} next) break;position=next;
            }
            Check.Require(rows==(scope==null?PastOneReply+3:scope.Path=="missing"?0:scope.Folder?3:1),"wrong scoped rows");
            Check.Require(scope==null ? pages>1 : pages==1,"sparse query sent unrelated pages, or the whole log fitted one page");
        }
    }

    private static async Task HistoryWindow(SyncShark.Host.Host host,string folder,int closed)
    {
        DateTimeOffset since=DateTime.Today.ToUniversalTime(), until=DateTime.Today.AddDays(1).ToUniversalTime();
        var pair=ResourceNames.NewId(); var files=new LogFiles();
        string Record(DateTimeOffset at)=>at.ToString(LogLine.TimestampFormat,System.Globalization.CultureInfo.InvariantCulture)+LogLine.FieldSeparator+LogLine.Effect("Upload","sample","","Remote",10);
        for(int i=0;i<closed;i++) {
            var path=files.Resolve(folder,pair,ResourceNames.NewId())!;
            File.WriteAllLines(path,Enumerable.Repeat(Record(since.AddHours(-1)),host.Settings.StoragePageSize));
            File.SetLastWriteTimeUtc(path,since.AddMinutes(-1).UtcDateTime);
        }
        var overlap=files.Resolve(folder,pair,ResourceNames.NewId())!;
        File.WriteAllLines(overlap,[Record(since.AddTicks(-1)),Record(since),Record(until)]);
        var original=new RunLines(pair,Path.GetFileNameWithoutExtension(overlap));
        var json=JsonSerializer.SerializeToElement(original,ApiWire.Json);
        Check.Require(!json.TryGetProperty("since",out _) && ApiWire.Input<RunLines>(json)==original,"unbounded wire contract changed");
        var query=original with {Since=since,Until=until};
        Check.Require(ApiWire.Input<RunLines>(JsonSerializer.SerializeToElement(query,ApiWire.Json))==query,"line window did not round trip");
        var request=new RunList(pair,Since:since);
        Check.Require(ApiWire.Input<RunList>(JsonSerializer.SerializeToElement(request,ApiWire.Json))==request,"list window did not round trip");
        async Task<(int Opens,long Bytes,int Rows)> Read(DateTimeOffset? start) {
            List<RunInfo> logs=[];
            await foreach(var (_,log) in host.RunReader.Runs(new(pair,Since:start),default)) logs.Add(log);
            using var wire=new MemoryStream();
            await PipeFrame.WriteAsync(wire,ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new Page<RunInfo>(logs,null))),default);
            int opens=0,rows=0;
            foreach(var log in logs.Where(l=>l.PreviousUtc==null)) {
                long after=0;
                do {
                    var reply=await host.RunReader.Lines(new(pair,log.Log,after,true,null,start,start.HasValue?until:null),default);
                    Check.Require(reply.IsOk(),"history read failed");var page=(LinePage)reply.Value!;
                    await PipeFrame.WriteAsync(wire,ApiWire.Frame(PipeFrame.Result,reply),default);opens++;rows+=page.Items.Count;
                    if(start.HasValue) Check.Require(page.PreviousUtc<start && page.Items.All(i=>i.At>=start && i.At<until),"cross-midnight rows or previous day lost");
                    if(page.Next is not {} next)break;after=next;
                }while(true);
            }
            return (opens,wire.Length,rows);
        }
        var before=await Read(null);var after=await Read(since);
        Check.Require(before.Opens==closed+1 && before.Rows==closed*host.Settings.StoragePageSize+3 && after.Opens==1 && after.Rows==1 && after.Bytes<before.Bytes,"Today still reads closed history or sends old rows");
        Console.WriteLine($"Today ({closed} closed + 1 overlap): {before.Opens} -> {after.Opens} opens; {before.Bytes} -> {after.Bytes} framed reply bytes");

        var start=since.AddMilliseconds(486);
        var run=new RunHistory(RunHistory.Repair,LogLine.Automatic,start,RunHistory.Completed);
        var id=ResourceNames.NewId();var pathClosed=files.Resolve(folder,pair,id)!;
        File.WriteAllLines(pathClosed,[start.ToString("O")+LogLine.FieldSeparator+run.Line()]);
        File.SetLastWriteTimeUtc(pathClosed,since.UtcDateTime);
        bool eligible=false;
        await foreach(var (_,row) in host.RunReader.Runs(new(pair,Since:start),default))
            if(row.Log==id) eligible=row.PreviousUtc==null;
        Check.Require(eligible,"A whole-second mtime hid the closed run at its own start");
    }
}
