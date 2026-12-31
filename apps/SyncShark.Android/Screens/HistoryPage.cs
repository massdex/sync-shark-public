using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.OS;
using Android.Views;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Owns Activity's visible query, run drill-down and list position.</summary>
internal sealed class HistoryPage
{
    private readonly Main ui;
    private CancellationTokenSource? visible;
    private ActivityScreen? screen;
    internal string Show = ActivityFilter.DefaultShow, Period = ActivityFilter.DefaultPeriod, Search = string.Empty;
    internal string? PairId;
    private HistoryPath? scope;
    internal HistoryPath? Scope => scope;
    internal int Days => Period==ActivityFilter.Retention ? Main.RetentionDays : ActivityFilter.Days(Period);
    internal void SelectPair(string? pair){if(PairId!=pair) scope=null; PairId=pair;}
    /// <summary>Drops all that belongs to the source that was shown: its rows, pair, path, day and opened run. Period, kind and search stay.</summary>
    internal void Forget()
    {
        Stop();
        memory.Reset();
        memory.ParentReading=default;
        Run=null; LastDay=null; PairId=null; scope=null;
    }
    internal void Target(string? pair,string? path,bool folder)
    {
        Forget();
        Show=ActivityFilter.DefaultShow; Period=ActivityFilter.Retention; PairId=pair;
        scope=string.IsNullOrEmpty(path)?null:new HistoryPath(path,folder); Search=folder?string.Empty:path ?? string.Empty;
        Operations.Clear(); Types.Clear();
    }
    internal HashSet<string> Operations = []; internal HashSet<FileGroup> Types = [];
    // Snapshot.Items supplies a real list, including for a known empty selection.
    internal IReadOnlyList<PairInfo> Pairs => memory.Pairs;
    internal readonly HistoryMemory memory;
    internal DateTime? LastDay;
    internal Bundle? Run { get; private set; }
    /// <summary>The read of what last arrived, or the opening one that covers it.</summary>
    internal Task Arriving { get; private set; } = Task.CompletedTask;
    internal bool HasDetail => Run != null;
    internal HistoryPage(Main ui, Bundle? state)
    {
        this.ui = ui;
        memory = (HistoryMemory)new AndroidX.Lifecycle.ViewModelProvider(ui).Get(Java.Lang.Class.FromType(typeof(HistoryMemory)));
        if (state == null) return;
        Show = state.GetString(nameof(Show)) ?? Show; Period = state.GetString(nameof(Period)) ?? Period;
        PairId = state.GetString(nameof(PairId)); Search = state.GetString(nameof(Search)) ?? string.Empty;
        Operations.UnionWith(state.GetStringArray(nameof(Operations)) ?? []);
        Types.UnionWith((state.GetStringArray(nameof(Types)) ?? []).Select(Enum.Parse<FileGroup>));
        if(state.ContainsKey(nameof(LastDay)))LastDay=new DateTime(state.GetLong(nameof(LastDay)));
        if(state.GetString(nameof(scope)) is {} path) scope=new HistoryPath(path,state.GetBoolean(nameof(HistoryPath.Folder)));
        Run = state.GetBundle(nameof(Run));
    }
    internal Bundle Store()
    {
        var state = new Bundle();
        state.PutString(nameof(Show),Show); state.PutString(nameof(Period),Period); state.PutString(nameof(PairId),PairId); state.PutString(nameof(Search),Search);
        state.PutStringArray(nameof(Operations),[..Operations]); state.PutStringArray(nameof(Types),Types.Select(t=>t.ToString()).ToArray());
        if(LastDay is {} day)state.PutLong(nameof(LastDay),day.Ticks);
        screen?.Saved();
        if(scope!=null){state.PutString(nameof(scope),scope.Path); state.PutBoolean(nameof(HistoryPath.Folder),scope.Folder);}
        state.PutBundle(nameof(Run),Run); return state;
    }
    internal void Stop()
    {
        screen?.Saved();
        visible?.Cancel(); visible?.Dispose(); visible = null; screen = null;
        if(!Arriving.IsCompletedSuccessfully) memory.Arrivals=-1; // It ends with the page, so the page reads again when it is shown.
        Arriving=Task.CompletedTask;
    }
    // One function: the new pairs are compared with those of the last time more than once, so these are replaced only after the last comparison.
    internal void HostChanged() {
        if(ui.Snapshot.Items is not {} own) {
            bool attached=screen!=null;
            Stop();
            memory.Reset();
            memory.ParentReading=default;
            memory.Pairs=[];
            if(attached) Open();
            return;
        }
        var away=ui.Away;
        if(away!=null && visible==null) return; // Nothing of another device is read for a page that is not seen.
        var pairs=away?.Known ?? own;
        var selected=Run?.GetString(nameof(RunLines.Pair))??PairId;
        // Only a list that just arrived can tell that the shown pair is gone; a new pair is chosen before its list arrives.
        if(selected!=null && !ReferenceEquals(memory.Pairs,pairs) && !pairs.Any(p=>p.Definition.Id==selected)) {
            // The page below a run of all pairs keeps its day.
            if(PairId!=null) LastDay=null;
            SelectPair(selected=null);
            Run=null;
            memory.ParentReading=default;
            ui.UpdateNavigation();
        }
        var request=Selection;
        bool Changed(string? id,bool logs) {
            IEnumerable<(string,string,string?)> Members(IEnumerable<PairInfo> rows)=>rows.Where(p=>id==null || p.Definition.Id==id)
                .Select(p=>(p.Definition.Id,p.Definition.ConnectionId,logs?p.CurrentLog:null));
            return memory.Instance!=ui.Snapshot.Instance || !Members(Pairs).ToHashSet().SetEquals(Members(pairs));
        }
        if(HasDetail && Changed(PairId,screen==null)) memory.ParentReading=default;
        bool same=ActivityReader.SameSelection(memory.Selection??memory.Reading.Page?.Next,request) && !Changed(selected,false);
        bool open=!same || screen==null && Changed(selected,true);
        // The filter button on screen says the name of the chosen pair, which can arrive or change after the button was made.
        bool renamed=PairId!=null && screen!=null && !HasDetail && ChosenName(Pairs)!=ChosenName(pairs);
        // As on Home, what failed is asked again with a new list, also when the device reports the same.
        bool again=away!=null && !ReferenceEquals(memory.Pairs,pairs) && ActivityClient.RetryRequest(memory.Reading.Page,memory.Reading.Retry)!=null;
        memory.Pairs=pairs;
        if(renamed) ui.UpdateNavigation();
        memory.Instance=ui.Snapshot.Instance;
        bool arrived=away!=null && memory.Arrivals!=away.Arrivals;
        // The list below a run is read again on the way back, unless it stands at older rows.
        if(arrived && memory.ParentReading.Above is not {Count:>0}) memory.ParentReading=default;
        if(open) {
            bool replace=screen!=null && (memory.Selection!=null || memory.Reading.Page!=null);
            if(replace) Stop();
            if(away!=null) memory.Arrivals=away.Arrivals;
            memory.Open(request,same);
            if(replace) {
                Open();
                Arriving=memory.Pending ?? Task.CompletedTask;
                return;
            }
        }
        ui.Follow(request.Query.Since);
        screen?.HostChanged();
        if(open) Arriving=memory.Pending ?? Task.CompletedTask;
        else if(arrived && screen!=null) {
            memory.Arrivals=away!.Arrivals;
            var read=Arriving=screen.Arrived();
            ui.Run(()=>read,visible!.Token);
        } else if(again) screen?.Retry();
    }
    /// <summary>What the page shows, opened at its newest row.</summary>
    internal ActivityRequest Selection {
        get {
            var (since,until)=ActivityFilter.Bounds(LastDay??DateTime.Today,Days);
            long? end=Run?.ContainsKey(nameof(RunLines.End))==true?Run.GetLong(nameof(RunLines.End)):null;
            return new(ActivityRead.Open,new(since,until,Show,Search,[..Operations],[..Types],Scope,Span:Opened,SpanEnd:end),
                ui.Away?.Device?.Account,Run?.GetString(nameof(RunLines.Pair))??PairId,Run?.GetString(nameof(RunLines.Log)),Device:ui.Away?.Device?.Id);
        }
    }
    internal void Preview() => new ActivityScreen(ui,this,CancellationToken.None).BuildView();
    internal void Resume()
    {
        if (visible != null) return;
        Open();
        ui.UpdateNavigation();
    }
    internal void Open()
    {
        Stop(); visible = CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        var token = visible.Token;
        screen = new ActivityScreen(ui,this,token);
        screen.BuildView();
        if(ui.Snapshot.Items!=null && ui.Snapshot.Generation!=null) HostChanged();
    }
    internal void DrillDown(RunLine line, RunHistory run)
    {
        LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,nameof(ClientKey.RunEvents));
        Stop();
        memory.ParentReading = memory.Reading;
        memory.ParentReading.Before=null;
        memory.Reset();
        Run = new Bundle(); Run.PutString(nameof(RunLines.Pair),line.Pair); Run.PutString(nameof(RunLines.Log),line.Log);
        Run.PutString(nameof(RunHistory),System.Text.Json.JsonSerializer.Serialize(run));
        if (run.Outcome is not (RunHistory.Running or RunHistory.Unexpected) && line.RecordEnd is {} end) Run.PutLong(nameof(RunLines.End),end);
        Open(); ui.UpdateNavigation();
    }
    /// <summary>Ends what only a page in front may do.</summary>
    internal void LeavePeer()
    {
        Stop();
        if(ui.Away!=null) memory.EndOpening();
    }
    internal void CloseDetail()
    {
        Stop();
        Run = null;
        memory.Reset();
        memory.Reading = memory.ParentReading;
        memory.ParentReading = default;
        Open();
        ui.UpdateNavigation();
    }
    internal void Changed() {
        Stop();
        memory.Reset();
        Open();
        ui.UpdateNavigation();
    }
    internal void Clear()
    {
        LastDay=null; Show = ActivityFilter.DefaultShow; Period = ActivityFilter.DefaultPeriod; PairId = null; scope=null; Search = string.Empty;
        Operations.Clear(); Types.Clear(); Changed();
    }
    internal bool Filtered => LastDay != null || ActivityFilter.IsActive(Show,Period,PairId) || Search.Length != 0 || Operations.Count != 0 || Types.Count != 0;
    internal void AddFilterItem(IMenu menu)
    {
        var item = menu.Add(0,Resource.Id.activity_filter,0,FilterName())!;
        item.SetIcon(Filtered ? Resource.Drawable.ic_filter_active : Resource.Drawable.ic_filter); item.SetShowAsAction(ShowAsAction.Always);
    }
    internal void Filters() => new HistoryFilters(ui,this).Show();
    /// <summary>The name of the filter button; with a filter on it also says which pair, period and kind are shown.</summary>
    private string FilterName()
    {
        if(!Filtered) return ClientText.Get(ClientKey.ActivityFilters);
        string?[] parts=[ui.GetString(Resource.String.filters_active),
            PairId==null ? ClientText.Get(ClientKey.AllPairs) : ChosenName(Pairs) ?? PairId,
            LastDay is {} day ? ActivityRows.DayText(day) : HistoryFilters.Periods(ui).First(p=>p.Id==Period).Label,
            ..(Operations.Count==0 ? HistoryFilters.Shows.Where(s=>s.Id==Show) : HistoryFilters.Kinds.Where(k=>Operations.Contains(k.Id))).Select(k=>k.Label)];
        return string.Join(ui.GetString(Resource.String.row_separator),parts);
    }
    private string? ChosenName(IReadOnlyList<PairInfo> pairs) => pairs.FirstOrDefault(p=>p.Definition.Id==PairId)?.Definition.Name;
    private RunHistory? Opened => Run?.GetString(nameof(RunHistory)) is {} text ? System.Text.Json.JsonSerializer.Deserialize<RunHistory>(text) : null;
}
