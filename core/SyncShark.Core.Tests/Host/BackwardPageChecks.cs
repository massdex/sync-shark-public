using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Host;

/// <summary>Proves raw page bounds using an unreadable prefix, without a running host or store.</summary>
internal static class BackwardPageChecks
{
    public static async Task Run()
    {
        var temp=Directory.CreateTempSubdirectory();
        try { await CheckLog(temp.FullName); } finally { temp.Delete(true); }
    }
    private static async Task CheckLog(string folder)
    {
        var host=new SyncShark.Host.Host(_=>throw new InvalidOperationException());host.Attach(null,null,"",folder,()=>{});
        var files=new LogFiles();var id=ResourceNames.NewId();var path=files.Resolve(folder,"pair",id)!;
        DateTimeOffset day=DateTimeOffset.UnixEpoch;
        string Line(int hour,string name)=>day.AddHours(hour).ToString("O")+LogLine.FieldSeparator+LogLine.Effect("Upload",name,"","Remote",1);
        var request=new RunLines("pair",id,ShowFiles:true,Older:new());
        var wide=new string('界',SettingsParser.Load().LogReadBufferBytes);
        await File.WriteAllTextAsync(path,Line(12,"first")+"\r\n"+Line(10,wide)+"\n"+"bad"+LogLine.TearMarker+"\n"+Line(11,"last")+"\n",new System.Text.UTF8Encoding(true));
        async Task<LinePage> Read(RunLines q){var r=await host.Lines(q,default);Check.Require(r.IsOk(),r.Status);return (LinePage)r.Value!;}
        var clock=await Read(request);
        Check.Require(clock.Older is {Before:null} && clock.Items.Select(r=>r.At.Hour).SequenceEqual(new[]{11,10,12}) && clock.Items[1].Event.Path==wide,"reverse append order, marked tear or UTF-8 crossing a block changed");
        Check.Require((await host.Lines(request with {Older=new(1)},default)).Status==ApiResult.Invalid,"accepted mid-record cursor");
        await File.AppendAllTextAsync(path,"unterminated");
        var torn=await host.Lines(request,default);
        Check.Require(torn.Status==ApiResult.Malformed && torn.Value is LinePage {Items.Count:3,Older.Before:null},"torn tail hid complete earlier records");
        var forward=await host.Lines(request with {Older=null},default);
        Check.Require(forward.Status==ApiResult.Malformed && forward.Value is LinePage {Items.Count:3},"forward tear discarded the preceding valid rows");
        Check.Require((await host.Lines(request with {End=clock.Position+100},default)).Status==ApiResult.Unreadable,"truncated fence reported as EOF");
        Check.Require((await host.Lines(request with {Log=ResourceNames.NewId()},default)).Status==ApiResult.Missing,"missing log reported as EOF");
        using(var denied=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
            Check.Require((await host.Lines(request,default)).Status==ApiResult.Unreadable,"denied log reported as EOF");
        }
        await File.WriteAllTextAsync(path,Line(10,"keep")+"\n"+Line(11,new string('a',PipeFrame.MaximumPayload*LogLine.LongestFieldEscape+1))+"\n");
        var hash=System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path));
        foreach(var direction in new[]{request,request with {Older=null}}){
            var reply=await host.Lines(direction,default);Check.Require(reply.Status==ApiResult.Unrepresentable && reply.Value is LinePage {Items:[{Event.Path:"keep"}]},"an oversized record hid the valid row or reported EOF");
        }
        var observed=System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path));Check.Require(hash.SequenceEqual(observed),"browsing changed log bytes");
        var tooWide=new string('x',PipeFrame.MaximumPayload*LogLine.LongestFieldEscape+1);
        await File.WriteAllTextAsync(path,Line(10,"keep")+"\n"+tooWide+LogLine.TearMarker+"\r\n"+Line(11,"also keep")+"\n");
        foreach(var direction in new[]{request,request with {Older=null}}){
            var page=await Read(direction);Check.Require(page.Items.Count==2,"large marked tear treated as oversized or malformed");
        }
        var n=SettingsParser.Load().StoragePageSize;var text=Line(10,"page")+"\n";long width=System.Text.Encoding.UTF8.GetByteCount(text);
        foreach(int count in new[]{10*n,100*n}) {
            // A full-history scan would encounter the malformed prefix. Each call must consume exactly n raw records.
            using(var writer=File.CreateText(path)){writer.WriteLine("malformed");for(int i=0;i<count;i++)writer.Write(text);}
            using var guard=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite);
            long end=guard.Length;var q=request;
            // Windows rejects any actual read overlapping this lock, even by another handle in this process.
            guard.Lock(0,end-2*n*width-SettingsParser.Load().LogReadBufferBytes);
            for(int i=1;i<=2;i++){
                var page=await Read(q);Check.Require(page.Position==end && page.Older?.Before==end-i*n*width && page.Items.Count==(i==1?n:0),"older scanned beyond its raw page or lost the snapshot");
                if(i==1){guard.Position=end;await guard.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Line(11,"newer")+"\n"));await guard.FlushAsync();}
                q=request with {Older=page.Older,End=end,Scope=new("unmatched",false)};
            }
            Console.WriteLine($"reverse records={count} raw={2*n} pageBytes={n*width} firstRows={n} sparseRows=0");
        }
        // A narrow forward scope replies after n raw records, so a burst of other paths cannot hold back an early match.
        using(var writer=File.CreateText(path)){writer.Write(Line(9,"match")+"\n");for(int i=0;i<3*n;i++)writer.Write(text);}
        var live=request with {Older=null,Scope=new("match",false)};var first=await Read(live);
        Check.Require(first.Items is [{Event.Path:"match"}] && first.Next==first.Position && first.Position<new FileInfo(path).Length,"scoped forward read scanned past its raw page");
        var empty=await Read(live with {After=first.Next!.Value});
        Check.Require(empty.Items.Count==0 && empty.Next>first.Next,"an empty scoped forward page did not advance");
    }
}
