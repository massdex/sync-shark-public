using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using Android.OS;
using Android.Views;
using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Owns Activity's visible query, run drill-down and list position.</summary>
internal sealed class HistoryPage
{
    private readonly Main ui;
    private CancellationTokenSource visible;
    private ActivityScreen screen;
    internal string Show = ActivityFilter.DefaultShow, Period = ActivityFilter.DefaultPeriod, PairId, Search = string.Empty;
    private HistoryPath scope;
    internal HistoryPath Scope => scope;
    internal int Days => Period==ActivityFilter.Retention ? Main.RetentionDays : ActivityFilter.Days(Period);
    internal void SelectPair(string pair){if(PairId!=pair) scope=null; PairId=pair;}
    internal void Target(string pair,string path,bool folder)
    {
        Stop();
        memory.ParentReading = default;
        Run=null; LastDay=null; Show=ActivityFilter.DefaultShow; Period=ActivityFilter.Retention; PairId=pair;
        scope=string.IsNullOrEmpty(path)?null:new HistoryPath(path,folder); Search=folder?string.Empty:path ?? string.Empty;
        Operations.Clear(); Types.Clear();
    }
    internal HashSet<string> Operations = []; internal HashSet<FileGroup> Types = [];
    // Snapshot.Items supplies a real list, including for a known empty selection.
    internal IReadOnlyList<PairInfo> Pairs => memory.Pairs;
    internal readonly HistoryMemory memory;
    internal DateTime? LastDay;
    internal Bundle Run { get; private set; }
    internal bool HasDetail => Run != null;
    internal HistoryPage(Main ui, Bundle state)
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
    }
    private ActivityRequest Selection()
        {
            var (since, until) = ActivityFilter.Bounds(LastDay ?? DateTime.Today, Days);
            var span = Run;
            var run = span == null ? null : JsonSerializer.Deserialize<RunHistory>(span.GetString(nameof(RunHistory)));
            long? end = span?.ContainsKey(nameof(RunLines.End)) == true ? span.GetLong(nameof(RunLines.End)) : null;
            return new(ActivityRead.Open, new(since, until, Show, Search, [..Operations],
                [..Types], Scope, Span: run, SpanEnd: end), Pair: span?.GetString(nameof(RunLines.Pair)) ?? PairId, DetailLog: span?.GetString(nameof(RunLines.Log)));
        }
    internal void HostChanged() {
        if(ui.Snapshot.Generation is not {} value || ui.Snapshot.Items is not {} pairs) {
            if(ui.Snapshot.Failed) { memory.Cancel(); screen?.Unavailable(); }
            return;
        }
        var input=Selection();
        bool Changed(string id) {
            IEnumerable<(string,string)> Members(IEnumerable<PairInfo> items)=>items.Where(p=>id==null || p.Definition.Id==id).Select(p=>(p.Definition.Id,p.Definition.ConnectionId));
            return memory.Instance!=ui.Snapshot.Instance || !Members(memory.Pairs).ToHashSet().SetEquals(Members(pairs));
        }
        if(HasDetail && Changed(PairId)) memory.ParentReading=default;
        bool changed=Changed(input.Pair) || memory.Reading.Request!=null && !ActivityReader.SameSelection(memory.Reading.Request,input);
        if(!memory.Pairs.Select(p=>(p.Definition.Id,p.CurrentLog)).SequenceEqual(pairs.Select(p=>(p.Definition.Id,p.CurrentLog)))) screen?.ResetSample();
        memory.Pairs=pairs; memory.Instance=ui.Snapshot.Instance;
        bool reopen=changed && screen?.Attached==true;
        if(reopen) Stop();
        if(changed) { memory.Cancel(); memory.Reading=default; }
        memory.Prepare(input);
        if(reopen) { Open(); return; }
        screen?.HostChanged(value);
    }
    internal void Sample(ref CancellationTokenSource sampling,bool active,Func<int,CancellationToken,Task> read) =>
        ActivityReader.FollowProgress(ref sampling,active,visible.Token,ct=>read(0,ct));
    internal void Preview() => new ActivityScreen(ui,this,CancellationToken.None).BuildView();
    internal void Resume() { if (visible == null) Open(); }
    internal void Open()
    {
        Stop(); visible = CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        var token = visible.Token;
        screen = new ActivityScreen(ui,this,token);
        screen.Open();
    }
    internal void DrillDown(RunLine line, RunHistory run)
    {
        Stop(); memory.Cancel(); memory.ParentReading = memory.Reading; memory.Reading = default;
        Run = new Bundle(); Run.PutString(nameof(RunLines.Pair),line.Pair); Run.PutString(nameof(RunLines.Log),line.Log);
        Run.PutString(nameof(RunHistory),System.Text.Json.JsonSerializer.Serialize(run));
        if (run.Outcome is not (RunHistory.Running or RunHistory.Unexpected) && line.RecordEnd is {} end) Run.PutLong(nameof(RunLines.End),end);
        Open(); ui.UpdateNavigation();
    }
    internal void LeavePeer() => Stop();
    internal void CloseDetail()
    {
        Stop();
        Run = null; memory.Cancel();
        memory.Reading = memory.ParentReading;
        memory.ParentReading = default;
        Open();
        ui.UpdateNavigation();
    }
    internal void Changed() { Stop(); memory.Cancel(); memory.Reading = default; Open(); ui.UpdateNavigation(); }
    internal void Clear()
    {
        LastDay=null; Show = ActivityFilter.DefaultShow; Period = ActivityFilter.DefaultPeriod; PairId = null; scope=null; Search = string.Empty;
        Operations.Clear(); Types.Clear(); Changed();
    }
    internal bool Filtered => ActivityFilter.IsActive(Show,Period,PairId) || Search.Length != 0 || Operations.Count != 0 || Types.Count != 0;
    internal void AddFilterItem(IMenu menu)
    {
        var title = Filtered ? ui.GetString(Resource.String.filters_active) : ClientText.Get(ClientKey.ActivityFilters);
        var item = menu.Add(0,Resource.Id.activity_filter,0,title);
        item.SetIcon(Filtered ? Resource.Drawable.ic_filter_active : Resource.Drawable.ic_filter); item.SetShowAsAction(ShowAsAction.Always);
    }
    internal void Filters() => new HistoryFilters(ui,this).Show();
}
