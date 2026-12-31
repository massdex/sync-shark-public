using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>Home's period, of this device or of the one picked in its place: reads the displayed pairs' logs once, counts their changes, keeps the newest rows and follows the current logs.</summary>
internal sealed class HomeHistory : ObservableObject
{
    private readonly IStructuredHost host;
    private readonly IHostClient? reader;
    private readonly FreshnessGate gate;
    private readonly Func<HomeScope> scope;
    private readonly Func<PairInfo,Action<RunLineRowViewModel>> complete;
    private readonly Action<string?> fail;
    private readonly DeviceChoice? devices;
    private CancellationTokenSource? sampling;
    private HistoryRow[] display=[];
    private bool samplingFailed, hasCounts;
    private RunLineRowViewModel[] recorded=[];
    private int previewCapacity;
    private (string? Pair,string Show,string Period,DateTime Day) shown;
    private Action? resume;
    // Decided when a read starts: it streams into empty counts, or holds the shown ones until it completes.
    private bool streamCounts;
    private HomeReadState state;

    /// <summary><paramref name="complete"/> gives a pair's kept rows their actions; <paramref name="fail"/> takes a read failure to show, or null once the history is readable again.</summary>
    internal HomeHistory(IStructuredHost host,IHostClient? reader,IUiDispatcher dispatcher,Func<HomeScope> scope,
        Func<PairInfo,Action<RunLineRowViewModel>> complete,Action<string?> fail,DeviceChoice? devices=null)
    {
        this.host=host; this.reader=reader; gate=new(dispatcher); this.scope=scope; this.complete=complete; this.fail=fail; this.devices=devices;
    }

    /// <summary>The app's one watch, which then also follows Home's logs; without it Home follows them itself.</summary>
    internal LogWatch? Logs { private get; set; }
    internal TimeProvider Clock { get; set; } = TimeProvider.System;
    private DateTime Today => Clock.GetLocalNow().Date;
    internal DateTime Since => DateTime.SpecifyKind(ActivityFilter.Bounds(Today,ActivityFilter.Days(scope().Period)).Since,DateTimeKind.Local);
    private (long Pieces, TextKey? Missing)? history;
    private bool Behind => history != devices?.History;
    /// <summary>Raised once for each reading of the running files, when all its rows are shown.</summary>
    internal event Action? WorkRead;
    internal bool MoreWork { get; private set; }
    internal bool SamplingFailed => samplingFailed;
    /// <summary>The newest rows that fit, working files first.</summary>
    internal IReadOnlyList<object> Recent { get; private set; } = [];
    /// <summary>The period's completed changes by category, in category order.</summary>
    internal IReadOnlyList<HomeCount> Counts { get; } = HomeChanges.Categories
        .Select(count => new HomeCount(count.Category,ClientText.Get(count.Label))).ToArray();
    internal bool Reading => ReadState==HomeReadState.Reading;
    internal bool LoadingCounts => Reading && !hasCounts;
    internal bool RefreshingCounts => Reading && !streamCounts;
    internal HomeReadState ReadState { get => state; private set {
        if(!SetProperty(ref state,value)) return;
        foreach(var name in new[]{nameof(HomeViewModel.Progress),nameof(Reading),nameof(LoadingCounts),nameof(RefreshingCounts),nameof(HomeViewModel.PartialStatus)}) OnPropertyChanged(name);
    } }
    /// <summary>Whether a new day began, or a part of the history could not be read: the next status read then reads again.</summary>
    internal bool Outdated => shown.Day!=default && shown.Day!=Today ||
        (devices?.Away == true ? !Reading && Behind : ReadState==HomeReadState.Partial && resume==null);
    // Rows already read still cover a smaller list; only a list the old capacity may have cut short needs a read, and a running read has kept only the old capacity.
    internal int PreviewCapacity { get => previewCapacity; set {
        var old=previewCapacity;
        if(SetProperty(ref previewCapacity,value) && (Reading ? value>old : value>recorded.Length && recorded.Length>=old)) NeedsReload?.Invoke();
    } }
    /// <summary>Raised when a grown list needs rows that were never read.</summary>
    internal event Action? NeedsReload;

    /// <summary>Forgets which scope is shown, so that the next read starts empty.</summary>
    internal void Forget() => shown=default;
    internal void ResetSampling() => sampling?.Cancel();
    internal void Pause() {
        sampling?.Cancel();
        gate.Advance();
        Logs?.FollowHome([]);
    }
    internal void Stop() { Pause(); resume=null; }
    /// <summary>Follows the logs again from their last position; false when only a new read can.</summary>
    internal bool Resume() {
        if(resume==null || shown.Day!=Today || Behind) return false;
        resume();
        FollowFiles();
        return true;
    }

    internal void Read()
    {
        var now=scope(); var next=(Pair: now.Selected,now.Show,now.Period,Day: Today);
        if (!hasCounts || (shown.Pair,shown.Period,shown.Day)!=(next.Pair,next.Period,next.Day)) ShowCounts(null);
        if(shown!=next) {
            shown=next;
            recorded=[];
            display=[];
            MoreWork=false;
            Recent=[];
            OnPropertyChanged(nameof(Recent));
        }
        SetProperty(ref streamCounts,!hasCounts,nameof(RefreshingCounts)); ReadState=HomeReadState.Reading;
        FollowFiles();
        history = devices?.History;
        if (reader != null && now.Pairs.Count!=0) _ = Read(reader,now,gate.Generation);
        else {
            if (devices?.Away == true) fail(null);
            if (devices is { Away:true, LastReport:null }) ShowCounts(null,none:null); // Not reported is not zero.
            ReadState=HomeReadState.Settled;
        }
    }

    // The snapshot and its resumed tail share one projection, generation and cursor per log so a resumed page cannot double-count rows.
    private async Task Read(IHostClient source,HomeScope now,long generation)
    {
        var ct=gate.Token; var rows=new List<RunLineRowViewModel>(); bool partial=false, unread=false, answered=false; // A damaged log gives its good lines, which are shown; what got no answer is unread, and what was shown stays. Either is read again.
        var (since,until)=ActivityFilter.Bounds(shown.Day,ActivityFilter.Days(now.Period));
        var counts=new HomeChanges(since,until);
        // A read streams into a panel that was empty when it started; a shown panel changes only to a complete read or by its tail's own lines.
        bool streamRows=recorded is [];
        int gaps=0;
        List<LogReader> logs=[];
        var other=devices?.Chosen; // Its keys, taken once, go with every request of this read.
        foreach(var pair in now.Pairs) {
            if(!gate.IsCurrent(generation)) return;
            var option=new PairOption(pair.Definition.Id,pair.Definition.Name); var finish=complete(pair);
            Func<RunLine,RunHistory?,RunLineRowViewModel> create=(line,run)=>new(line,option,run,other);
            // Another device's run without its end can still be going, so it is left out, as on Activity.
            Func<RunLineRowViewModel,bool> ready=row=>{if(other!=null && row.Run?.Outcome==RunHistory.Unexpected)return false;finish(row);return true;};
            void Accept(IReadOnlyList<RunLine> page,ActivityHistory<RunLineRowViewModel> projection) {
                foreach(var line in page) {
                    counts.Add(line);
                    projection.Accept(line,now.Show,since,until,rows,PreviewCapacity,r=>r.Line,create,ready);
                }
            }
            try {
                var stopped=await LogReader.ReadLogs(source,new(pair.Definition.Id,Since:since.ToUniversalTime(),Account:other?.Account,Device:other?.Id),log=>{
                    var projection=new ActivityHistory<RunLineRowViewModel>(log.Current);
                    return LogReader.ReadHistory(source,ActivityFilter.PeriodRead(pair.Definition.Id,log.Log,now.Show,since,until) with { Account=other?.Account,Device=other?.Id },apply=>gate.FinishReadAsync(generation,apply),(result,page)=> {
                        partial |= !result.IsOk(); unread |= !result.IsOk() && !result.LogDamaged(); answered |= result.IsOk() || page.Count!=0;
                        if(page.Count!=0) { Accept(page,projection); Publish(false,streamRows,counts,rows); }
                    }, ct, atEnd: log.Log==pair.CurrentLog ? (position,ordinal)=> {
                        var display=new LogReader(); bool gap=false;
                        display.Select(new(pair.Definition.Id,log.Log,ShowFiles:true),position,ordinal);
                        display.Deliver=e=>gate.Apply(generation,e,append=>{
                            if(append.Closed)return;
                            // The status read re-follows a faulted tail from its cursor; the log's next delivered page ends its gap.
                            if(gap!=(append.Error!=null)) { gap=!gap; gaps+=gap ? 1 : -1; ReadState=partial || gaps!=0 ? HomeReadState.Partial : HomeReadState.Settled; }
                            AcceptTail(unread,counts,rows,()=>Accept(append.Lines,projection));
                        });
                        logs.Add(display);
                    } : null);
                }, ct);
                if(!gate.IsCurrent(generation)) return;
                if(stopped!=null) { partial=true; unread|=stopped.Status!=ApiResult.Faults.Partial; }
            } catch(Exception ex) { if(!gate.IsCurrent(generation)) return; partial=unread=true; fail(global::SyncShark.Cli.Shared.LogFiles.Report(nameof(HomeHistory),ex)); }
        }
        await gate.FinishReadAsync(generation, () => {
            Finish(partial, unread, answered, streamRows, counts, rows, other != null, () => {
                generation = gate.Generation;
                Follow(source, logs);
            });
            if (Behind) NeedsReload?.Invoke();
        });
    }
    private void Follow(IHostClient source,List<LogReader> logs) {
        if(scope().Peer is not {} peer || !peer.Methods.Contains(HostMethods.HostWatch)) return;
        if(Logs!=null) Logs.FollowHome(logs);
        else LogReader.FollowLogs(host,source,logs,gate.Token);
    }
    private void ShowCounts(HomeChanges? counts,long? none=0) {
        foreach(var count in Counts) count.Count=counts?[count.Category] ?? none;
        SetProperty(ref hasCounts, counts != null, nameof(LoadingCounts));
    }
    private void Publish(bool complete,bool streamRows,HomeChanges counts,List<RunLineRowViewModel> rows) {
        if(complete || streamCounts) ShowCounts(counts);
        // A new list rebuilds every row: publish only a changed set, cut to the current capacity even when it shrank during a read.
        while(rows.Count>PreviewCapacity) rows.RemoveAt(rows.Count-1);
        if(complete || streamRows) ShowRows(rows);
    }
    private void Finish(bool partial,bool unread,bool answered,bool streamRows,HomeChanges counts,List<RunLineRowViewModel> rows,bool away,Action follow) {
        if(partial && !answered && !hasCounts) ShowCounts(null,none:null); // Nothing was read and nothing is shown: the numbers are not known.
        else Publish(!unread,streamRows,counts,rows);
        if (away) fail(unread ? ClientText.Get(ClientKey.ActivityUnreadable) : null);
        ReadState=partial ? HomeReadState.Partial : HomeReadState.Settled;
        if(!partial || away && !unread) resume=follow; // The status listener reads a partial catch-up again; a whole one is only resumed. What another device lacks here comes with its next arrival.
        // The tail adds its lines to what is shown, so an unread catch-up keeps following without showing a lower prefix.
        if(unread) {
            rows.Clear();
            rows.AddRange(recorded);
        }
        follow();
    }
    // An unread catch-up's shown counts include lines its own tally lacks; a tail page adds to the shown counts, keeping that difference.
    private void AcceptTail(bool unread,HomeChanges counts,List<RunLineRowViewModel> rows,Action accept) {
        Span<long> held=stackalloc long[Counts.Count];
        if(unread) for(int i=0;i<held.Length;i++) held[i]=(Counts[i].Count ?? 0)-counts[Counts[i].Category];
        accept();
        for(int i=0;i<held.Length;i++) Counts[i].Count=counts[Counts[i].Category]+held[i];
        ShowRows(rows);
    }
    internal void FollowFiles() {
        if(devices?.Away==true) return; // Another device's files in progress are not known.
        var now=scope(); var (since,until)=ActivityFilter.Bounds(Today,ActivityFilter.Days(now.Period));
        var selection=new ActivityRequest(ActivityRead.Open,new(since,until,now.Show,"",[],[]),now.Account is {Length:>0} account?account:null,now.Selected is {Length:>0} pair?pair:null);
        _=ActivityProgress.FollowProgress(ref sampling,gate.Token,()=> { var current=scope(); return (current.Usable?selection:null,current.Pairs,PreviewCapacity,0,PreviewCapacity,samplingFailed?null:display,null,MoreWork); },
            host.Call,(work,_,more)=>{
                if(samplingFailed) { samplingFailed=false; fail(null); }
                ShowRows(recorded,work,more);
            },()=>{
                samplingFailed=true;
                fail(ClientText.Get(ClientKey.ActivityUnreadable));
                WorkRead?.Invoke();
            });
    }
    private void ShowRows(IEnumerable<RunLineRowViewModel> rows,HistoryRow[]? work=null,bool more=false) {
        if(work!=null) MoreWork=more;
        recorded=rows as RunLineRowViewModel[] ?? rows.ToArray();
        var next=RunLineRowViewModel.Preview(ref display,work,MoreWork,PreviewCapacity,
            Recent.Cast<RunLineRowViewModel>(),recorded);
        if(!next.SequenceEqual(Recent)) {
            Recent=next;
            OnPropertyChanged(nameof(Recent));
        }
        if(work!=null) WorkRead?.Invoke();
    }
}
