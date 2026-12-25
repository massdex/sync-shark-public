using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

/// <summary>Proves backward paging against physical logs, without a running host or store.</summary>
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
        async Task<LinePage> Read(RunLines q){var r=await host.RunReader.Lines(q,default);Check.Require(r.IsOk(),r.Status);return (LinePage)r.Value!;}
        var clock=await Read(request);
        Check.Require(clock.Older is {Before:null} && clock.Items.Select(r=>r.At.Hour).SequenceEqual(new[]{11,10,12}) && clock.Items[1].Event.Path==wide,"reverse append order, marked tear or UTF-8 crossing a block changed");
        Check.Require((await host.RunReader.Lines(request with {Older=new(1)},default)).Status==ApiResult.Invalid,"accepted mid-record cursor");
        await File.AppendAllTextAsync(path,"unterminated");
        var torn=await host.RunReader.Lines(request,default);
        Check.Require(torn.Status==ApiResult.Malformed && torn.Value is LinePage {Items.Count:3,Older.Before:null},"torn tail hid complete earlier records");
        var forward=await host.RunReader.Lines(request with {Older=null},default);
        Check.Require(forward.Status==ApiResult.Malformed && forward.Value is LinePage {Items.Count:3},"forward tear discarded the preceding valid rows");
        Check.Require((await host.RunReader.Lines(request with {End=clock.Position+100},default)).Status==ApiResult.Unreadable,"truncated fence reported as EOF");
        Check.Require((await host.RunReader.Lines(request with {Log=ResourceNames.NewId()},default)).Status==ApiResult.Missing,"missing log reported as EOF");
        using(var denied=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
            Check.Require((await host.RunReader.Lines(request,default)).Status==ApiResult.Unreadable,"denied log reported as EOF");
        }
        await File.WriteAllTextAsync(path,Line(10,"keep")+"\n"+Line(11,new string('a',PipeFrame.MaximumPayload*LogLine.LongestFieldEscape+1))+"\n");
        var hash=System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path));
        foreach(var direction in new[]{request,request with {Older=null}}){
            var reply=await host.RunReader.Lines(direction,default);Check.Require(reply.Status==ApiResult.Unrepresentable && reply.Value is LinePage {Items:[{Event.Path:"keep"}]},"an oversized record hid the valid row or reported EOF");
        }
        var observed=System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path));Check.Require(hash.SequenceEqual(observed),"browsing changed log bytes");
        var tooWide=new string('x',PipeFrame.MaximumPayload*LogLine.LongestFieldEscape+1);
        await File.WriteAllTextAsync(path,Line(10,"keep")+"\n"+tooWide);
        var length=new FileInfo(path).Length;
        var records=new List<LogFiles.Record>();
        await foreach(var record in files.Backward(path,length,checked((int)length),default)) records.Add(record);
        Check.Require(records is [_, {WellFormed:false}, {Oversized:false,Text:var kept}] && kept==Line(10,"keep"),"oversized torn tail hid the preceding record");
        await File.WriteAllTextAsync(path,Line(10,"keep")+"\n"+tooWide+LogLine.TearMarker+"\r\n"+Line(11,"also keep")+"\n");
        foreach(var direction in new[]{request,request with {Older=null}}){
            var page=await Read(direction);Check.Require(page.Items.Count==2,"large marked tear treated as oversized or malformed");
        }
        var failures = new List<string>();
        foreach (int pages in new[] { 10, 100 }) {
            await PageBoundaries(host, request, path, day, Line, pages, failures);
        }
        await MarkersAndClose(host, request, path, day, failures);
        await ScopeAndSize(host, request, path, day, Line, failures);
        foreach (int logs in new[] { 1, 45 }) {
            await ColdOpen(host, folder, logs, Line, failures);
        }
        await Windows(host,folder,Line);
        await Indexed(host,folder);
        await Residual(host,folder);
        await EmptySlices(folder);
        Check.Require(failures.Count == 0, string.Join("; ", failures));
    }

    private static async Task PageBoundaries(SyncShark.Host.Host host, RunLines request, string path,
        DateTimeOffset day, Func<int,string,string> line, int pages, List<string> failures)
    {
        int n = host.Settings.StoragePageSize, block = host.Settings.LogReadBufferBytes;
        var text = line(10,"page") + "\n";
        long width = System.Text.Encoding.UTF8.GetByteCount(text);
        var old = string.Concat(Enumerable.Repeat(text, pages * n));
        var window = request with { Since = day.AddDays(1) };
        await File.WriteAllTextAsync(path, "malformed\n" + old);
        var empty = await host.RunReader.Lines(window, default);
        if (empty.Status != ApiResult.Malformed || empty.Value is not LinePage { Items.Count: 0, Older.Before: null } exhausted ||
            exhausted.PreviousUtc != day.AddHours(10)) failures.Add($"{pages} pages: lost malformed prefix or false continuation");

        var search = await host.RunReader.Lines(window with { Older = new(Search:true) }, default);
        long cut = (block + width - 1) / width * width;
        Check.Require(search.IsOk() && search.Value is LinePage { Items.Count: 0 } scanned && scanned.Older?.Before == scanned.End - cut,
            "Search did not stop at the first record crossing the byte threshold");
        using var cancel = new CancellationTokenSource();
        var scan = host.RunReader.Lines(window, cancel.Token);
        cancel.Cancel();
        try { await scan; throw new InvalidDataException("cancelled scan completed"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }

        var recent = line(24,"page") + "\n";
        await File.WriteAllTextAsync(path, old + string.Concat(Enumerable.Repeat(recent, n + 5)));
        using var guard = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        long end = guard.Length, before = end - n * width;
        guard.Lock(0, before - block);
        var first = await host.RunReader.Lines(window, default);
        Check.Require(first.IsOk() && first.Value is LinePage head && head.End == end && head.Position == end &&
            head.Older?.Before == before && head.Items.Count == n && head.Items[^1].RecordStart == before, "wrong first physical page");
        guard.Unlock(0, before - block);
        guard.Lock(before, end - before);
        guard.Position = end;
        await guard.WriteAsync(System.Text.Encoding.UTF8.GetBytes(recent));
        await guard.FlushAsync();
        var second = await host.RunReader.Lines(window with { End = end, Older = new(before) }, default);
        if (!second.IsOk() || second.Value is not LinePage { Items.Count: 5, Older.Before: null } tail ||
            tail.Position != end || tail.End != end || tail.Items[0].RecordEnd != before || tail.Items[^1].RecordStart != old.Length ||
            tail.PreviousUtc != day.AddHours(10)) failures.Add($"{pages} pages: replayed consumed bytes or failed to exhaust old prefix");
        Console.WriteLine($"old rows={pages*n} empty={empty.Status} first={before} second={((LinePage?)second.Value)?.Older?.Before} searchBytes={cut}");
    }

    private static async Task MarkersAndClose(SyncShark.Host.Host host, RunLines request, string path, DateTimeOffset day, List<string> failures)
    {
        var run = new RunHistory(RunHistory.AutoSync, LogLine.Automatic, day, RunHistory.Running);
        var end = run with { Outcome = RunHistory.Paused };
        await File.WriteAllLinesAsync(path, [day.ToString("O") + LogLine.FieldSeparator + run.Line(),
            day.AddMinutes(-1).ToString("O") + LogLine.FieldSeparator + end.Line()]);
        await host.Gate.WaitAsync();
        Task<Wake> closing;
        try {
            closing = host.Watch(new(0, request.Pair, request.Log, 0), default);
            Check.Require(!closing.IsCompleted, "close proof bypassed the writer gate");
            var filtered = await host.RunReader.Lines(request with { Since = day }, default);
            if (!filtered.IsOk() || filtered.Value is not LinePage { Items: [var last, var start] } ||
                RunHistory.Read(last.Event) != end || RunHistory.Read(start.Event) != run) failures.Add("rollback End or Start dropped");
        } finally { host.Gate.Release(); }
        var wake = await closing;
        Check.Require(wake.Closed && wake.Available && wake.Position == new FileInfo(path).Length && wake.Fault == null,
            "the unfiltered close proof lost its terminal marker");
    }

    private static async Task ScopeAndSize(SyncShark.Host.Host host, RunLines request, string path, DateTimeOffset day,
        Func<int,string,string> line, List<string> failures)
    {
        await File.WriteAllLinesAsync(path, [line(1,"selected"), line(2,"other"), line(3,"selected"), line(4,"selected")]);
        var window = request with { Since = day.AddHours(3), Until = day.AddHours(4), Scope = new("selected",false) };
        foreach (var q in new[] { window, window with { Older = null } }) {
            var result = await host.RunReader.Lines(q, default);
            var prior = day.AddHours(q.Older == null ? 2 : 1);
            if (!result.IsOk() || result.Value is not LinePage { Items: [var hit] } page || hit.At != window.Since ||
                page.PreviousUtc != prior) failures.Add("scoped prior day or half-open interval changed");
        }
        await File.WriteAllLinesAsync(path, [line(3,"keep"), line(1,new string('x', PipeFrame.MaximumPayload))]);
        var wide = await host.RunReader.Lines(window with { Scope = null }, default);
        if (wide.Status != ApiResult.Unrepresentable || wide.Value is not LinePage { Items: [{ Event.Path: "keep" }] })
            failures.Add("a filtered record concealed an unrepresentable row");
    }

    private static async Task ColdOpen(SyncShark.Host.Host host, string folder, int logs, Func<int,string,string> line, List<string> failures)
    {
        var day = DateTimeOffset.UnixEpoch.AddDays(1).LocalDateTime.Date;
        var query = new ActivityQuery(day, day.AddDays(1), ActivityFilter.FileChanges, "", new HashSet<string>(), new HashSet<FileGroup>());
        int calls = 0, rows = 0, bytes = 0;
        var pair = new PairInfo(new("cold","Pair A","","","","a",new([],[]),null,null),false,null,null,null);
        var files = new LogFiles();
        var old = string.Concat(Enumerable.Repeat(line(-24,"old") + "\n", host.Settings.StoragePageSize * 2 + 1));
        var selection = new HashSet<string>();
        for (int i = 0; i <= logs; i++) {
            var id = ResourceNames.NewId();
            string path = files.Resolve(folder,pair.Definition.Id,id)!;
            await File.WriteAllTextAsync(path, i < logs ? old : line(24,"hit") + "\n");
            selection.Add(id);
        }
        async IAsyncEnumerable<(string,RunInfo)> List(RunList input, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
            await foreach (var item in host.RunReader.Runs(input,ct)) if (selection.Contains(item.Item2.Log)) yield return item;
        }
        var days = new List<DateTime>();
        var result = await ActivityReader.ReadPage(new(ActivityRead.Open,query),[pair],List,async (request,ct,previous) => {
            var slice = await host.RunReader.Lines(request,ct,previous);
            calls++;
            rows += ((LinePage)slice.Value!).Items.Count;
            bytes += ApiWire.ResultFrame(slice).Length;
            return slice;
        },host.Settings.StoragePageSize,"PC","bin",day => { days.Add((DateTime)day!); return Task.CompletedTask; },default);
        Console.WriteLine($"old logs={logs} total={calls} returned={rows} internalBytes={bytes} pageBytes={ApiWire.ResultFrame(result).Length}");
        if (!result.IsOk() || result.Value is not ActivityPage { Rows: [{ Line.Event.Path: "hit" }], OlderAvailable: false } page ||
            calls != logs + 1 || rows != 1 || days.Count != 1 || page.Next.PreviousDay != days.Single())
            failures.Add($"{logs} logs: extra calls, wrong prior day or payload before first hit");
    }

    private static async Task Residual(SyncShark.Host.Host host,string folder) {
        var files=new LogFiles();var pair=ResourceNames.NewId();var id=ResourceNames.NewId();var path=files.Resolve(folder,pair,id)!;
        var day=DateTime.Today;var at=new DateTimeOffset(day).AddHours(1);var width=host.Settings.LogReadBufferBytes;
        string Line(string name)=>at.ToString("O")+LogLine.FieldSeparator+LogLine.Effect("Upload",name,"","Remote",1)+"\n";
        var whole=Line(new string('a',width-Line("").Length));
        await File.WriteAllTextAsync(path,whole);
        var index=new SyncShark.Host.ActivityIndex(files,host.Settings);await index.Extend(path,width,default);
        var q=new ActivityRequest(ActivityRead.Open,new(day,day.AddDays(1),ActivityFilter.FileChanges,"missing",[],[]));
        ActivityReader.Matches(q.Query.Search,DeviceWords.Device,DeviceWords.Bin,out var field,out var label);
        var input=new RunLines(pair,id,ShowFiles:true,Since:at.AddHours(-1),Until:at.AddHours(1),Older:new());
        Task<ApiResult> Read(CancellationToken ct=default)=>host.RunReader.Read(input,ct,_=>Task.CompletedTask,index,q,"Pair A",field,label,new(host.Settings));
        Check.Require((await Read()).Value is LinePage { Items.Count:0,Older.Before:null },"empty tail did not use the verified boundary");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try { await Read(cancelled.Token);throw new InvalidDataException("cancelled indexed scan completed"); }
        catch(OperationCanceledException) when(cancelled.IsCancellationRequested) { }
        int limit=PipeFrame.MaximumPayload-SyncShark.Host.RunReader.Envelope(true,true)-(host.Settings.StoragePageSize-1)*index.Bound;
        foreach(int extra in new[]{0,1}) {
            var name="x";
            int Size()=>SyncShark.Host.RunReader.Size(new(at,RunEvent.Parse(LogLine.Effect("Upload",name,"","Remote",1)),width+Line(name).Length,false,width));
            name=new string('x',limit-Size()+1);name=new string('x',name.Length+limit-Size()+extra);
            Check.Require(Size()==limit+extra,"tail size fixture");
            using(var tail=File.OpenWrite(path)) { tail.Position=width;await tail.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Line(name))); }
            var reply=await Read();
            Check.Require(reply.IsOk() && reply.Value is LinePage page && page.Items.Count==1+extra && page.Older?.Before==null,
                "residual bound equality must cross once; one byte over must finish raw");
        }
    }

    private static async Task Indexed(SyncShark.Host.Host host,string folder) {
        var files=new LogFiles();var id=ResourceNames.NewId();var log=ResourceNames.NewId();var path=files.Resolve(folder,id,log)!;
        var pair=new PairInfo(new(id,"Pair A","","","","a",new([],[]),null,null),false,null,null,null);
        var day=DateTime.Today;var at=new DateTimeOffset(day).AddHours(1);
        string Line(string body,int days=0)=>at.AddDays(days).ToString("O")+LogLine.FieldSeparator+body+"\r\n";
        string Effect(string text,int days=0)=>Line(LogLine.Effect("Upload",text,"","Remote",1),days);
        var marker=new RunHistory(RunHistory.Repair,LogLine.Automatic,at,RunHistory.Running);
        var first=Effect("folder/selected.txt");
        var text=first+Line(marker.Line())+string.Concat(Enumerable.Range(0,host.Settings.StoragePageSize*2).Select(i=>
            i%2==0 ? Effect("folder/café界.txt") : Line(LogLine.Of("Wait","","","",""))))+
            Line((marker with {Outcome=RunHistory.Completed}).Line())+Effect("folder/prior",-1)+Effect("folder/past",-3);
        await File.WriteAllTextAsync(path,text,new System.Text.UTF8Encoding(true));
        var index=new SyncShark.Host.ActivityIndex(files,host.Settings);
        var length=new FileInfo(path).Length;
        await index.Extend(path,length,default);
        var copy=path+ResourceNames.ActivitySuffix;
        Check.Require(index.Available(path) && new FileInfo(copy).Length>0,"no covered intervals");
        var open=new ActivityRequest(ActivityRead.Open,new(day,day.AddDays(1),ActivityFilter.FileChanges,"",[],[]),Pair:id);
        async Task<(ApiResult Result,List<DateTime> Days)> Read(ActivityRequest q,bool cached) {
            var days=new List<DateTime>();var search=ActivityReader.Matches(q.Query.Search,DeviceWords.Device,DeviceWords.Bin,out var field,out var label);
            var window=new SyncShark.Host.ActivityBlockWindow(host.Settings);
            var result=await ActivityReader.ReadPage(q,[pair],host.RunReader.Runs,(input,ct,previous)=>cached
                ? host.RunReader.Read(input,ct,previous,index,q,pair.Definition.Name,field,label,window) : host.RunReader.Lines(input,ct,previous),
                host.Settings.StoragePageSize,DeviceWords.Device,DeviceWords.Bin,d=>{days.Add((DateTime)d!);return Task.CompletedTask;},default,search);
            return (result,days);
        }
        async Task<ActivityPage> Same(ActivityRequest q) {
            var expected=await Read(q,false);var actual=await Read(q,true);
            Check.Require(ApiWire.ResultFrame(expected.Result).SequenceEqual(ApiWire.ResultFrame(actual.Result)) && expected.Days.SequenceEqual(actual.Days),
                "indexed reply, continuation or previous day changed: "+q.Query.Search);
            return (ActivityPage)actual.Result.Value!;
        }
        var all=open.Query with {Show=ActivityFilter.AllActivity};
        foreach(var query in new[]{all,all with {Show=ActivityFilter.Runs},all with {Path=new("folder",true),Search="cafe\u0301"},
            all with {Path=new("folder/selected.txt",false)},all with {Operations=["FilterWait","FilterUpload"],Types=[FileGroup.CodeText,FileGroup.Images]},
            all with {Search="Pair A"},all with {Search="Upload folder"},all with {Search="missing"}}.Concat(
            ActivityMatch.Operations.Select(op=>all with {Operations=[op.Key]})).Concat(Enum.GetValues<FileGroup>().Select(type=>all with {Types=[type]}))
            .Concat(Enumerable.Range(RunHistory.Upload,RunHistory.Move+1).Select(category=>all with {Category=category})))
            await Same(open with {Query=query});
        var page=await Same(open);var above=new List<HistoryKey>();
        foreach(var direction in new[]{ActivityRead.Older,ActivityRead.Newer,ActivityRead.Older}) {
            var sent=ActivityReader.ScrollRequest(page.Next,direction,1,above);page=await Same(sent);
            Check.Require(ActivityReader.AcceptScroll(sent,page.Next,above),"indexed move rejected");
        }
        var miss=open with {Query=open.Query with {Search="missing"}};
        using(var guard=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete)) {
            guard.Lock(0,1);
            var raw=await Read(miss,false);var skipped=await Read(miss,true);
            Check.Require(raw.Result.Status==ApiResult.Partial && skipped.Result.IsOk(),"an excluded range was read or the raw error was hidden");
            var failed=await Read(open with {Query=open.Query with {Search="selected"}},true);
            Check.Require(failed.Result.Status==ApiResult.Partial && failed.Result.Value is ActivityPage {Next.Positions:[{FailedRead.Older:not null}]},"original failure lost Retry");
            guard.Unlock(0,1);
            var retry=((ActivityPage)failed.Result.Value!).Next with {Action=ActivityRead.Retry};
            Check.Require((await Same(retry)).Rows is [{Line.Event.Path:"folder/selected.txt"}],"Retry missed the selected original");
            guard.Lock(System.Text.Encoding.UTF8.GetPreamble().Length+System.Text.Encoding.UTF8.GetByteCount(first),1);
            Check.Require((await Read(miss,true)).Result.Status==ApiResult.Partial,"marker read failure hidden");
        }
        using(var guard=File.Open(copy,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete)) {
            guard.Lock(0,guard.Length);await Same(miss);guard.Unlock(0,guard.Length);
        }
        using(File.Open(copy,FileMode.Open,FileAccess.Read,FileShare.None))await Same(open);
        using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))Check.Require((await Read(miss,true)).Result.Status==ApiResult.Partial,"denied source ignored");
        using(var torn=File.OpenWrite(copy))torn.SetLength(torn.Length-1);
        index=new(files,host.Settings);await index.Extend(path,length,default);await Same(miss);
        await File.AppendAllTextAsync(path,Effect("tail")+Effect("folder/older",-2));
        await Same(open with { Query=all with { Path=new("folder",true) } });
        await File.AppendAllTextAsync(path,"bad"+LogLine.TearMarker+"\n"+Effect("tail")+Line(LogLine.Of("Stage",nameof(RunHistory),"","{","")));
        await Same(open);
        await File.WriteAllTextAsync(path,Effect("replacement"));
        Check.Require((await Same(open)).Rows is [{Line.Event.Path:"replacement"}],"old prefix survived shrink");
    }

    private static async Task EmptySlices(string folder) {
        // Two slots distinguish the start of a slice from its last record. Keep each copy read inside one block.
        var settings=SettingsParser.Load() with { StoragePageSize=2,LogReadBufferBytes=16 };
        var host=new SyncShark.Host.Host(_=>throw new InvalidOperationException(),null!,(_,_)=>throw new InvalidOperationException(),settings);
        host.Attach(null,null,"",folder,()=>{});
        var files=new LogFiles();var index=new SyncShark.Host.ActivityIndex(files,settings);
        var day=DateTime.Today;var at=new DateTimeOffset(day).AddHours(1);
        string Line(string body,int days=0)=>at.AddDays(days).ToString("O")+LogLine.FieldSeparator+body+"\n";
        var miss=Line(LogLine.Effect("Upload","other","","Remote",1));
        var hit=Line(LogLine.Effect("Upload","selected","","Remote",1));
        var marker=Line(new RunHistory(RunHistory.Repair,LogLine.Automatic,at,RunHistory.Completed).Line());
        var gap=string.Concat(Enumerable.Repeat(miss,2*settings.StoragePageSize));
        foreach(var (first,following) in new[]{(marker,""),(hit,""),(hit,miss)}) {
            var id=ResourceNames.NewId();var log=ResourceNames.NewId();var path=files.Resolve(folder,id,log)!;
            var pair=new PairInfo(new(id,"Pair A","","","","a",new([],[]),null,null),false,null,null,null);
            var request=new ActivityRequest(ActivityRead.Open,new(day,day.AddDays(1),ActivityFilter.FileChanges,"selected",[],[]),Pair:id);
            var copyPath=path+ResourceNames.ActivitySuffix;
            await File.WriteAllTextAsync(path,first);
            await index.Extend(path,files.Length(path),default);
            var blockBytes=files.Length(copyPath);
            await File.AppendAllTextAsync(path,following+gap);
            var end=files.Length(path);var before=end-System.Text.Encoding.UTF8.GetByteCount(gap);
            await index.Extend(path,end,default);
            var calls=new List<RunLines>();var days=new List<DateTime>();
            int returned=0,examined=0;
            async Task<ActivityPage> Page(ActivityRequest q,string status=ApiResult.Ok) {
                calls.Clear();days.Clear();returned=examined=0;
                var window=new SyncShark.Host.ActivityBlockWindow(settings);
                var match=ActivityReader.Matches(q.Query.Search,"PC","bin",out var field,out var label);
                var result=await ActivityReader.ReadPage(q,[pair],host.RunReader.Runs,async (input,token,previous)=>{
                    calls.Add(input);
                    var reply=await host.RunReader.Read(input,token,previous,index,q,pair.Definition.Name,field,value=>{
                        if(value==nameof(RunEventKind.Effect))examined++;
                        return label(value);
                    },window);
                    if(reply.Value is LinePage slice)returned+=slice.Items.Count;
                    return reply;
                },settings.StoragePageSize,"PC","bin",value=>{days.Add((DateTime)value!);return Task.CompletedTask;},default,match);
                Check.Require(result.Status==status,result.Status);
                return (ActivityPage)result.Value!;
            }
            var page=await Page(request);
            Check.Require(calls.Count==2 && calls[1].Older?.Before==before && calls[1].End==end && !page.OlderAvailable &&
                (first==marker ? page.Next.Positions!.Single().Ended?.Count==1 : page.Rows is [{Line.Event.Path:"selected"}]),
                "empty slices did not stop exactly before the marker or match slice");
            if(first==hit && following.Length==0) {
                await File.AppendAllTextAsync(path,hit+miss);
                await index.Extend(path,files.Length(path),default);
                var sparse=await Page(request);
                Check.Require(calls.Count==3 && sparse.Rows.Length==2 && sparse.Rows[0].Line.RecordStart==end &&
                    sparse.Rows[1].Line.RecordStart==0,"separated matches changed order or reopened each empty slice");
            }
            if(following.Length==0)continue;

            var absent=request with {Query=request.Query with {Search="absent"}};
            Check.Require((await Page(absent)).Next.Positions is [{Before:0,Fault:null}] && calls.Count==1,"miss did not exhaust in one read");
            using var cancelled=new CancellationTokenSource();
            int visits=0;
            bool Count(string value) {
                if(value==nameof(RunEventKind.Effect) && ++visits>settings.StoragePageSize)cancelled.Cancel();
                return false;
            }
            try {
                await host.RunReader.Read(new(id,log,ShowFiles:true,Older:new()),cancelled.Token,null,index,absent,"Pair A",_=>false,Count,new(settings));
                throw new InvalidDataException("scan returned before cancellation in its second slice");
            } catch(OperationCanceledException) when(cancelled.IsCancellationRequested) { }

            await File.AppendAllTextAsync(path,Line(LogLine.Effect("Upload","prior","","Remote",1),-1));
            page=await Page(request);
            Check.Require(calls.Count==2 && calls[1].Older?.Before==before && calls[1].End==files.Length(path) &&
                days.SequenceEqual([day.AddDays(-1)]) && page.Rows is [{Line.Event.Path:"selected"}],"raw tail lost progress or changed the slice boundary");
            using var source=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete);
            using var copy=File.Open(copyPath,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete);
            foreach(bool copyFault in new[]{false,true}) {
                if(copyFault)copy.Lock(0,blockBytes);
                source.Lock(0,1);
                var failed=await Page(request,ApiResult.Partial);
                if(copyFault)Check.Require(examined==2*settings.StoragePageSize+2,"copy fault rescanned committed slices");
                Check.Require(calls.Count==2 && failed.Next.Positions is [{Fault:ApiResult.Unreadable,FailedRead:var read}] &&
                    read==calls[1] && read?.Older?.Before==before,"failure did not retain the exact later slice input");
                source.Unlock(0,1);
                var retry=await Page(failed.Next with {Action=ActivityRead.Retry});
                Check.Require(calls.Count==1 && returned==(copyFault ? 2 : 1) && calls[0].Older?.Before==before && retry.Rows is [{Line.Event.Path:"selected"}] &&
                    retry.Next.Positions is [{Fault:null,Before:0}],"Retry repeated the empty prefix or lost the selected row");
                if(copyFault)copy.Unlock(0,blockBytes);
            }
            // Preserve the pin as for an append, but break the first descriptor's link after publication.
            await copy.WriteAsync(new byte[blockBytes]);copy.SetLength(copy.Length+1);await copy.FlushAsync();
            page=await Page(request);
            Check.Require(calls.Count==2 && calls[1].Older?.Before==before && returned==2 && page.Rows is [{Line.Event.Path:"selected"}] &&
                page.Next.Positions is [{Fault:null,Before:0}],"broken chain did not replay just its own slice raw");
        }
    }

    private static async Task Windows(SyncShark.Host.Host host, string folder, Func<int,string,string> line) {
        var files = new LogFiles();
        var id = ResourceNames.NewId();
        var path = files.Resolve(folder,"window",id)!;
        var pair = new PairInfo(new("window","Pair A","","","","a",new([],[]),null,null),false,null,null,null,CurrentLog:id);
        var query = new ActivityQuery(DateTime.MinValue,DateTime.MaxValue,ActivityFilter.FileChanges,"",[],[]);
        var open = new ActivityRequest(ActivityRead.Open,query,Pair:"window");
        var reads = new List<RunLines>();
        int listings = 0;
        Func<RunLines,bool>? deny = null;
        bool writerOpen = false;
        async IAsyncEnumerable<(string,RunInfo)> List(RunList input,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
            listings++;
            await foreach (var item in host.RunReader.Runs(input,ct)) yield return item;
        }
        Task<ApiResult> Read(ActivityRequest request,int count = 2) => ActivityReader.ReadPage(request,[pair],List,async (input,ct,day) => {
            reads.Add(input);
            if (deny?.Invoke(input) == true) return new(ApiResult.Unreadable);
            var result = await host.RunReader.Lines(input,ct,day);
            if (!writerOpen || result.Value is not LinePage page) return result;
            return result with { Value = page with { Items = page.Items.Select(i => i with {
                Open = RunHistory.Read(i.Event)?.Outcome == RunHistory.Running }).ToArray() } };
        },count,"PC","bin",_ => Task.CompletedTask,default);
        async Task<ActivityPage> Expect(ActivityRequest request,params string[] names) {
            var reply = await Read(request);
            Check.Require(reply.IsOk() && reply.Value is ActivityPage,reply.Status);
            var page = (ActivityPage)reply.Value!;
            Check.Require(page.Rows.Select(row => row.Line.Event.Path).SequenceEqual(names),"Expected " + string.Join(",",names));
            Check.Require(page.Next.Anchor!.Select(key => key.RecordEnd).SequenceEqual(page.Rows.Select(row => row.Line.Sequence)),"not physical identities");
            return page;
        }
        await File.WriteAllLinesAsync(path,[line(12,"one"),line(10,"two"),line(11,"three"),line(11,"four"),line(11,"five")]);
        var latest = await Expect(open,"five","four");
        var above = new List<HistoryKey>();
        async Task<ActivityPage> Move(ActivityPage from,ActivityRead direction,params string[] expected) {
            var sent = ActivityReader.ScrollRequest(from.Next,direction,1,above);
            var page = await Expect(sent,expected);
            Check.Require(ActivityReader.AcceptScroll(sent,page.Next,above),"healthy seed refused");
            return page;
        }
        reads.Clear();
        var middle = await Move(latest,ActivityRead.Older,"four","three");
        var released = latest.Next.Anchor![0];
        bool reread = reads.Any(q => q.Older == null && q.After == released.RecordStart && q.End == released.RecordEnd);
        var old = await Move(middle,ActivityRead.Older,"three","two");
        var bottom = await Move(old,ActivityRead.Older,"two","one");
        Check.Require(!bottom.OlderAvailable && above.Count == 3,"lost the bottom or displaced keys");
        reads.Clear();
        old = await Move(bottom,ActivityRead.Newer,"three","two");
        Check.Require(reads.Count == 3 && reads.All(q => q.Older == null && q.End > q.After),"up scanned a gap or duplicated a seek");
        middle = await Move(old,ActivityRead.Newer,"four","three");
        var back = await Move(middle,ActivityRead.Newer,"five","four");
        Check.Require(above.Count == 0 && back.Next.Anchor!.SequenceEqual(latest.Next.Anchor!),"up changed physical order");
        await Expect(back.Next,"three","two");
        await File.AppendAllLinesAsync(path,[line(7,"six"),line(8,"seven"),line(9,"eight"),line(10,"nine")]);
        var grown = await Expect(back.Next with { Action = ActivityRead.Newer, Growth = new("window",id,new FileInfo(path).Length) },"nine","eight");
        var seam = await Expect(grown.Next,"seven","six");
        await Expect(seam.Next,"five","four");
        Check.Require(listings == 1,"a continuation relisted the retained history");
        var wrong = latest.Next.Anchor![0] with { RecordStart = latest.Next.Anchor[0].RecordStart + 1 };
        Check.Require(!(await Read(latest.Next with { Action = ActivityRead.Newer, Anchor = [wrong] })).IsOk(),"accepted a mid-record key");
        var saved = latest.Next with { Action = ActivityRead.Newer };
        var hidden = path + ".away";
        ActivityPage keyed;
        File.Move(path,hidden);
        try {
            var missingCurrent = await Read(saved);
            Check.Require(missingCurrent.Status == ApiResult.Partial && missingCurrent.Value is ActivityPage {
                Next.Positions: [{ Fault: ApiResult.Missing, FailedRead: not null }] },"missing active log reset the selection");
            keyed = (ActivityPage)missingCurrent.Value!;
            var held = new List<HistoryKey> { released };
            Check.Require(!ActivityReader.AcceptScroll(saved,keyed.Next,held) && held.SequenceEqual([released]),
                "failed seed without a prefix committed");
            var failedUp = saved with { Prefix = [released], Anchor = saved.Anchor![1..] };
            Check.Require(!ActivityReader.AcceptScroll(failedUp,keyed.Next,held) && held.SequenceEqual([released]),
                "failed upward seed popped a key");
            var pruned = await ActivityReader.ReadPage(saved,[pair with { CurrentLog = null }],List,host.RunReader.Lines,
                2,"PC","bin",_ => Task.CompletedTask,default);
            Check.Require(pruned is { Status: ApiResult.Missing, Value: null } && listings == 2,"retired absence was not proven by listing");
        } finally { File.Move(hidden,path); }
        reads.Clear();
        var recoveredKey = await Read(keyed.Next with { Action = ActivityRead.Retry });
        Check.Require(recoveredKey.IsOk() && recoveredKey.Value is ActivityPage { Rows: [{ Line.Event.Path: "five" },..] } &&
            reads.Contains(keyed.Next.Positions!.Single().FailedRead!),"Retry did not recover the positioned key");
        var four = (ActivityPage)(await Read(back.Next with { Action = ActivityRead.Newer },4)).Value!;
        var shortDown = ActivityReader.ScrollRequest(four.Next,ActivityRead.Older,1,above);
        var positions = four.Next.Positions!.ToArray();
        reads.Clear();
        var lastPage = (ActivityPage)(await Read(shortDown,4)).Value!;
        Check.Require(lastPage.Rows.Select(x => x.Line.Event.Path).SequenceEqual(["five","four","three"]) &&
            reads.Count(q => q.After == four.Next.Anchor![0].RecordStart) == 1,"free capacity lost the retained prefix");
        Check.Require(ActivityReader.AcceptScroll(shortDown,four.Next,above) && above.Count == 0 &&
            ReferenceEquals(positions[0],four.Next.Positions![0]),"zero move mutated the reply or stack");
        var rotated = ResourceNames.NewId();
        var other = files.Resolve(folder,"window",rotated)!;
        await File.WriteAllLinesAsync(other,[line(20,"rotated"),line(21,"newest")]);
        var firstNew = await ActivityReader.ReadPage(latest.Next with { Action = ActivityRead.Newer, Growth = new("window",rotated) },
            [pair with { CurrentLog = rotated }],List,host.RunReader.Lines,2,"PC","bin",_ => Task.CompletedTask,default);
        Check.Require(firstNew.Value is ActivityPage { Rows: [{ Line.Event.Path: "newest" },{ Line.Event.Path: "rotated" }], OlderAvailable: true } &&
            listings == 2,"new source lost to a full old window or relisted history");
        await Expect(((ActivityPage)firstNew.Value!).Next,"five","four");
        var badHead = latest.Next.Positions![0] with { HeadAt = DateTimeOffset.UnixEpoch };
        Check.Require((await Read(latest.Next with { Positions = [badHead] })).Status == ApiResult.Invalid,"trusted a forged saved label");
        var duplicate = latest.Next with { Action = ActivityRead.Newer, Prefix = [latest.Next.Anchor![0]] };
        Check.Require((await Read(duplicate)).Status == ApiResult.Invalid,"accepted duplicate physical identities");
        var outside = latest.Next with { Positions = [badHead with { Pair = "other" }] };
        Check.Require((await Read(outside)).Status == ApiResult.Invalid,"cursor widened the pair selection");
        using (var denied = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)) {
            var incomplete = await Read(open);
            Check.Require(incomplete.Status == ApiResult.Partial && incomplete.Value is ActivityPage { Rows.Length: 2 } partial &&
                partial.Next.Positions!.Single(pos => pos.Log == id) is { End: null, Fault: ApiResult.Unreadable, FailedRead.Older: not null },
                "capture failure erased healthy rows or lost retry");
            var retry = ((ActivityPage)incomplete.Value!).Next with { Action = ActivityRead.Retry };
            Check.Require((await Read(retry)).Status == ApiResult.Partial,"repeated denial became empty success");
            denied.Dispose();
            var recovered = await Expect(retry,"newest","rotated");
            Check.Require(recovered.OlderAvailable && recovered.Next.Positions!.All(p => p.Fault == null),"retry lost the recovered source");
        }
        var missing = await Read(open with { Query = query with { Search = "absent" } });
        Check.Require(missing.IsOk() && missing.Value is ActivityPage { Rows.Length: 0, OlderAvailable: false },"miss reported before exhaustion");
        var start = new RunHistory(RunHistory.AutoSync,LogLine.Automatic,DateTimeOffset.UnixEpoch,RunHistory.Running);
        string Mark(RunHistory run) => run.Start.ToString("O") + LogLine.FieldSeparator + run.Line();
        await File.WriteAllLinesAsync(path,[line(1,"before"),Mark(start),line(2,"inside"),Mark(start with { Outcome = RunHistory.Paused }),
            line(3,"after"),line(4,"after"),line(5,"after"),line(6,"after")]);
        var detail = open with { DetailLog = id, Query = query with { Span = start } };
        var finished = await Expect(detail,"inside");
        await File.WriteAllLinesAsync(path,[line(1,"before"),Mark(start),line(2,"inside")]);
        var running = await Expect(detail,"inside");
        Check.Require(running.Next.Positions is [{ Before: 0, Closed: false }],"Start did not exhaust the detail boundary");
        await File.AppendAllLinesAsync(path,[line(3,"inside too"),Mark(start with { Outcome = RunHistory.Paused }),line(4,"next")]);
        var closed = await Read(running.Next with { Action = ActivityRead.Newer, Growth = new("window",id,new FileInfo(path).Length) },3);
        Check.Require(closed.Value is ActivityPage { Rows: [{ Line.Event.Path: "inside too" },{ Line.Event.Path: "inside" }],
            Next.Positions: [{ Before: 0, Closed: true }], OlderAvailable: false },"live detail crossed Start or End");
        Check.Require(!finished.OlderAvailable && finished.Next.Positions!.Single().Closed,"finished detail leaked adjacent history");
        await File.WriteAllLinesAsync(path,[line(1,"before"),line(2,new string('界',PipeFrame.MaximumPayload / 8)),line(3,new string('界',PipeFrame.MaximumPayload / 8))]);
        var wide = open with { Query = query with { Search = "界" } };
        var firstWide = (ActivityPage)(await Read(wide)).Value!;
        var nextWide = (ActivityPage)(await Read(firstWide.Next)).Value!;
        Check.Require(firstWide.Rows is [var last] && nextWide.Rows is [var previous] && last.Line.RecordStart == previous.Line.RecordEnd &&
            !nextWide.OlderAvailable,"escaped frame lost an adjacent row");
        await File.WriteAllLinesAsync(path,[line(1,"界"),line(2,new string('界',PipeFrame.MaximumPayload / 8)),line(3,new string('界',PipeFrame.MaximumPayload / 8))]);
        var newestWide = (ActivityPage)(await Read(wide)).Value!;
        var olderWide = (ActivityPage)(await Read(newestWide.Next)).Value!;
        above.Add(newestWide.Next.Anchor![0]);
        above.Add(olderWide.Next.Anchor![0]);
        var peek = ActivityReader.ScrollRequest(olderWide.Next with { Anchor = olderWide.Next.Anchor[1..] },ActivityRead.Newer,2,above);
        var shortUp = (ActivityPage)(await Read(peek)).Value!;
        Check.Require(ActivityReader.AcceptScroll(peek,shortUp.Next,above),"short upward movement was not accepted");
        Check.Require(shortUp.Next.Anchor!.SequenceEqual(olderWide.Next.Anchor[..1]) && above.SequenceEqual(newestWide.Next.Anchor),
            "byte-short up skipped the nearest or popped the farthest key");

        await File.WriteAllTextAsync(other,string.Empty);
        await File.WriteAllLinesAsync(path,Enumerable.Range(1,5).Select(n => line(n,n.ToString())));
        var full = (ActivityPage)(await Read(open,4)).Value!;
        above.Clear();
        var down = ActivityReader.ScrollRequest(full.Next,ActivityRead.Older,3,above);
        reads.Clear();
        var final = (ActivityPage)(await Read(down,4)).Value!;
        Check.Require(final.Rows.Select(r => r.Line.Event.Path).SequenceEqual(["4","3","2","1"]) && !final.OlderAvailable &&
            ActivityReader.AcceptScroll(down,final.Next,above) && above.SequenceEqual(full.Next.Anchor![..1]) &&
            !reads.Any(q => q.After == full.Next.Anchor![0].RecordStart) && reads.Count(q => q.Older == null) == 4,
            "short move did not read only the retained remainder and lower head");
        var all = open with { Query = query with { Show = ActivityFilter.AllActivity } };
        await File.WriteAllLinesAsync(path,[line(1,"before"),Mark(start),line(2,"inside"),line(3,"tail")]);
        deny = q => q.Older == null;
        var proof = await Read(all,4);
        Check.Require(proof.Status == ApiResult.Partial && proof.Value is ActivityPage { Rows: [{ Line.Event.Path: "tail" }, { Line.Event.Path: "inside" }] },
            "retired-Start proof crossed an unreadable boundary");
        deny = null;
        var retried = await Read(((ActivityPage)proof.Value!).Next with { Action = ActivityRead.Retry },4);
        Check.Require(retried.IsOk() && retried.Value is ActivityPage { Rows: [_,_,{ Run.Outcome: RunHistory.Unexpected },{ Line.Event.Path: "before" }] },
            "Retry treated the multi-record proof as one key");

        await File.WriteAllLinesAsync(path,[line(1,"before"),Mark(start),line(2,"inside")]);
        writerOpen = true;
        var active = (ActivityPage)(await Read(all,1)).Value!;
        var fence = new FileInfo(path).Length;
        var nextRun = start with { Start = start.Start.AddHours(1) };
        await File.AppendAllLinesAsync(path,[Mark(start with { Outcome = RunHistory.Paused }),Mark(nextRun),Mark(nextRun with { Outcome = RunHistory.Completed })]);
        var growth = active.Next with { Action = ActivityRead.Newer, Growth = new("window",id,new FileInfo(path).Length) };
        deny = q => q.After == fence;
        var stopped = await Read(growth,1);
        Check.Require(stopped.Status == ApiResult.Partial && ((ActivityPage)stopped.Value!).Next.Positions!.Single(p => p.Log == id).Forward == fence,
            "failed growth advanced its cursor");
        deny = null;
        var settled = await Read(((ActivityPage)stopped.Value!).Next with { Action = ActivityRead.Retry },4);
        Check.Require(settled.IsOk() && settled.Value is ActivityPage { Rows: [{ Run.Outcome: RunHistory.Completed },{ Run.Outcome: RunHistory.Paused },
            { Line.Event.Path: "inside" },{ Line.Event.Path: "before" }], OlderAvailable: false },"growth retry lost a row or left an unsettled Start");
        Check.Require(!reread,"full downward movement reread a released key");
    }
}
