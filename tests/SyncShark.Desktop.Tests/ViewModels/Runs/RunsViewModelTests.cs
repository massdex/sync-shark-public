using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

public sealed class RunsViewModelTests
{
    [Theory]
    [InlineData("MoveRemote", "old folder", "new folder", "Renamed to new folder")]
    [InlineData("RenameCaseLocal", "Folder/file", "folder/FILE", "Renamed to FILE")]
    [InlineData("MoveLocal", "a/file", "other/nested/new", "Moved to other/nested")]
    [InlineData("MoveRemote", "a/file", "file", "Moved to pair root")]
    [InlineData("RenameCaseRemote", "", "legacy", "Renamed on Dropbox")]
    [InlineData("Upload", "", "new", "Uploaded to Dropbox")]
    public async Task Destination_search_shows_recorded_action(string op,string oldPath,string path,string action)
    {
        var host=TestHost.CreateHost(); var entry=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,op,path,oldPath,op.EndsWith("Local")?"Local":"Remote"));
        var proxy=new TestHostProxy(host){ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([entry],1,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Search=path};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.NotEmpty(vm.Runs); Assert.All(vm.Runs,row=>{
            Assert.Equal(action,DesktopText.ActionText(row.Line.Event)); Assert.StartsWith(action,row.Subtitle);
            if(oldPath.Length!=0) Assert.Contains(row.DetailFields,f=>f.Label=="Previous path" && f.Value==oldPath);
        });
    }

    [Fact]
    public async Task Publishes_matches_before_the_last_page_returns()
    {
        var host=TestHost.CreateHost(); var release=new TaskCompletionSource<ApiResult>();
        var line=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,"Upload","sample","","ok"));
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>q.After==0 ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(line,2000).ToArray(),2000,2000))) : release.Task};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host);
        var load=vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        try { Assert.False(load.IsCompleted); Assert.NotEmpty(vm.Runs); Assert.Equal(DesktopText.Get("ActivityReading"),vm.RunsEmptyState); }
        finally { release.SetResult(new(ApiResult.Ok,new LinePage([],2000,null))); await load; }
        Assert.Null(vm.RunsEmptyState);
    }

    [Fact]
    public async Task Current_log_append_after_the_snapshot_updates_Activity_without_another_history_read()
    {
        var host=TestHost.CreateHost(); var status=await TestHost.ReadStatusAsync(host);
        var pair=TestHost.Pair(status,TestHost.DesignPairId);
        var log=(await TestHost.DesignAutoSyncSummaryAsync(host)).RunId;
        var proxy=new TestHostProxy(host);
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host);
        await vm.ApplyPairsAsync([pair with {CurrentLog=log}],true);
        var reads=proxy.HistoryReads;
        Assert.False(vm.Snapshot);Assert.Null(vm.RunsEmptyState);
        var line=host.EmitLiveLine(log,"append",isPerFile:true);
        Assert.Contains(vm.Runs,r=>r.Line==line);Assert.Equal(reads,proxy.HistoryReads);
        await vm.ApplyPairsAsync([pair with {CurrentLog=null}],true);
        Assert.True(vm.Snapshot);
        var stale=host.EmitLiveLine(log,"stale",isPerFile:true);
        Assert.DoesNotContain(vm.Runs,r=>r.Line==stale);
    }

    [Fact]
    public async Task Repair_ending_today_opens_its_start_from_yesterday()
    {
        var host=TestHost.CreateHost();DateTimeOffset start=DateTime.Today;
        LogLineInfo[] lines=[new(start.AddTicks(-1),Massdex.SyncShark.Desktop.Host.Fake.FakeHostSamples.RepairStart),new(start,new(RunEventKind.Stage,"inside","","","")),new(start,Massdex.SyncShark.Desktop.Host.Fake.FakeHostSamples.RepairEnd)];
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(lines.Where(l=>!(l.At<q.Since)).ToArray(),3,null,start.AddTicks(-1))))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Show="AllActivity"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.True(vm.HasOlder);Assert.DoesNotContain(vm.Runs,r=>r.Line.At<start);
        await vm.Runs.First(r=>r.IsMarker).PrimaryCommand!.ExecuteAsync();
        Assert.Equal(new long[]{3,2,1},vm.Runs.Select(r=>r.Line.Sequence));
    }

    [Theory]
    [InlineData("Today",1)]
    [InlineData("SevenDays",7)]
    [InlineData("ThirtyDays",30)]
    public async Task Home_counts_the_whole_period_even_with_no_preview_rows(string period,int days)
    {
        var host=TestHost.CreateHost();var since=DateTime.Today.AddDays(1-days).ToUniversalTime();
        var until=DateTime.Today.AddDays(1).ToUniversalTime();var seen=new List<RunLines>();
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>{
            seen.Add(q);var row=new LogLineInfo(since,new(RunEventKind.Effect,"Upload","sample","","ok"));
            return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(row,101).ToArray(),101,null)));
        }};
        var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_=>{},_=>{},_=>{},reader:proxy);
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.Progress) && home.Progress==string.Empty)done.TrySetResult();};
        if(period==home.Period)home.Reload();else home.Period=period;
        await done.Task;Assert.NotEmpty(seen);Assert.All(seen,q=>{Assert.Equal(since,q.Since);Assert.Equal(until,q.Until);});
        Assert.Equal(string.Empty,home.Progress);Assert.Empty(home.Recent);Assert.Equal(101L*seen.Count,home.Counts[0]);
    }

    [Fact]
    public async Task Older_requests_the_previous_recorded_day_with_the_search_still_applied()
    {
        var host=TestHost.CreateHost();DateTimeOffset old=DateTime.Today.AddDays(-5);
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,q.Since>old
            ? new LinePage([],1,null,old) : new LinePage([new(old,new(RunEventKind.Effect,"Upload","needle","","ok")),new(old,new(RunEventKind.Effect,"Upload","other","","ok"))],2,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Search="needle"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.True(vm.HasOlder);Assert.Empty(vm.Runs);await vm.Older.ExecuteAsync();
        Assert.NotEmpty(vm.Runs);Assert.All(vm.Runs,row=>Assert.Equal("needle",row.Title));
    }

    [Theory]
    [InlineData(ApiResult.Ok,"ActivityNoMatch")]
    [InlineData(ApiResult.Unreadable,"ActivityUnreadable")]
    public async Task Empty_and_unreadable_are_distinct(string status,string key)
    {
        var host=TestHost.CreateHost();var proxy=new TestHostProxy(host){ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(status,new LinePage([],0,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host);
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.Equal(DesktopText.Get(key),vm.RunsEmptyState);
    }

    [Fact]
    public async Task Failed_effect_keeps_recorded_fields_and_search_reads_the_second_page()
    {
        var host=TestHost.CreateHost();var at=DateTimeOffset.Now;
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,q.After==0?new LinePage([],17,17):new LinePage([new(at,new(RunEventKind.Effect,"Upload","sample.txt","denied","Failed"))],40,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Search="denied"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.NotEmpty(vm.Runs);Assert.All(vm.Runs,row=>{Assert.Equal("sample.txt",row.Title);Assert.Contains("Failed",row.Subtitle);Assert.False(row.IsCompletedEffect);Assert.Equal(at,row.Line.At);Assert.Equal(TestHost.DesignPairId,row.Line.Pair);});
    }
    [Fact]
    public async Task Repair_action_limits_rows_to_its_own_span_and_log()
    {
        var host=TestHost.CreateHost(); var at=DateTimeOffset.Now;
        LogLineInfo Line(string text)=>new(at,new(RunEventKind.Stage,text,"","",""));
        var proxy=new TestHostProxy(host){ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([Line("before"),new(at,Massdex.SyncShark.Desktop.Host.Fake.FakeHostSamples.RepairStart),Line("inside"),new(at,Massdex.SyncShark.Desktop.Host.Fake.FakeHostSamples.RepairEnd),Line("after")],5,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Show="AllActivity"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        var marker=vm.Runs.First(row=>row.PrimaryCommand!=null); vm.Detail=marker;
        Assert.Contains(vm.Runs,row=>row.Line.Event.What=="before"); await marker.PrimaryCommand!.ExecuteAsync();
        Assert.Equal(new long[]{4,3,2},vm.Runs.Select(row=>row.Line.Sequence)); Assert.All(vm.Runs,row=>Assert.Equal(marker.Line.Log,row.Line.Log));
    }
}
