using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class EffectSizeChecks
{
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
            var host = new SyncShark.Host.Host(_ => throw new InvalidOperationException());
            host.Attach(null,null,"",folder.FullName,()=>{});
            var result = await host.Lines(new("pair",id,ShowFiles:true),default);
            Check.Require(result is { Status: "ok", Value: LinePage { Items: [ { Event.Size:null }, { Event.Size:null },
                { Event.Size:null }, { Event.Size:0 }, { Event.Size:5_000_000_000 } ], Next:null } }, "retained Effect sizes changed");
            var rows = JsonSerializer.SerializeToElement((LinePage)result.Value!,ApiWire.Json).GetProperty("items");
            Check.Require(!rows[0].GetProperty("event").TryGetProperty("size",out _) &&
                rows[3].GetProperty("event").GetProperty("size").GetInt64() == 0, "wire size must distinguish absent from zero");
            using (var log=new RunLog(new LogFiles(),path,SettingsParser.Load().LogBufferCharacters)) {
                for(int i=0;i<10000;i++) log.Line(LogLine.Effect("Upload",i.ToString(),"","Remote",i));
            }
            long position=0; int count=0,pages=0;
            while(true) {
                var reply=await host.Lines(new("pair",id,position,ShowFiles:true),default);
                var page=(LinePage)reply.Value!;
                var bytes=ApiWire.Frame(PipeFrame.Result,reply).Length-1;
                Check.Require(reply.IsOk() && bytes<=PipeFrame.MaximumPayload && page.Position>position,"page exceeded wire limit or stalled");
                if(pages++==0) Check.Require(page.Position>SettingsParser.Load().LogReadBufferBytes*2,"first page stopped at file buffer");
                count+=page.Items.Count; if(page.Next is not {} next) break; position=next;
            }
            Check.Require(pages>1 && count==10005,"lost continuation rows");
        } finally { folder.Delete(true); }
    }
}
