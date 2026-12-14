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
        var reader = new ActivityReader(query, host.Settings.StoragePageSize, "PC", "bin", async (request, ct) => {
            var result = await host.RunReader.Lines(request, ct);
            calls++;
            rows += ((LinePage)result.Value!).Items.Count;
            bytes += ApiWire.ResultFrame(result).Length;
            return result;
        });
        var files = new LogFiles();
        var old = string.Concat(Enumerable.Repeat(line(-24,"old") + "\n", host.Settings.StoragePageSize * 2 + 1));
        for (int i = 0; i <= logs; i++) {
            var id = ResourceNames.NewId();
            string path = files.Resolve(folder,"pair",id)!;
            await File.WriteAllTextAsync(path, i < logs ? old : line(24,"hit") + "\n");
            reader.Select("pair", id, "Pair A", false);
        }
        int first = 0;
        await reader.Page(false, default, () => { if (first == 0 && reader.Rows.Count != 0) first = calls; });
        Console.WriteLine($"old logs={logs} first={first} total={calls} returned={rows} replyBytes={bytes}");
        if (reader.Fault != null || reader.Rows is not [{ Line.Event.Path: "hit" }] || reader.OlderAvailable ||
            first != logs + 1 || calls != first || rows != 1) failures.Add($"{logs} logs: extra calls or payload before first hit");
    }
}
