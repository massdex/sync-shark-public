using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
        Run=null; Reading=default; LastDay=null; Show=ActivityFilter.DefaultShow; Period=ActivityFilter.Retention; PairId=pair;
        scope=string.IsNullOrEmpty(path)?null:new HistoryPath(path,folder); Search=folder?string.Empty:path ?? string.Empty;
        Operations.Clear(); Types.Clear();
    }
    internal HashSet<string> Operations = []; internal HashSet<FileGroup> Types = [];
    internal IReadOnlyList<PairInfo> Pairs = [];
    internal HistoryPosition[] Reading;
    internal DateTime? LastDay;
    private HistoryPosition[] parentReading;
    internal Bundle Run { get; private set; }
    internal bool HasDetail => Run != null;
    internal HistoryPage(Main ui, Bundle state)
    {
        this.ui = ui;
        if (state == null) return;
        Show = state.GetString(nameof(Show)) ?? Show; Period = state.GetString(nameof(Period)) ?? Period;
        PairId = state.GetString(nameof(PairId)); Search = state.GetString(nameof(Search)) ?? string.Empty;
        Operations.UnionWith(state.GetStringArray(nameof(Operations)) ?? []);
        Types.UnionWith((state.GetStringArray(nameof(Types)) ?? []).Select(Enum.Parse<FileGroup>));
        if(state.ContainsKey(nameof(LastDay)))LastDay=new DateTime(state.GetLong(nameof(LastDay)));
        Reading=Restore(state,nameof(Reading));
        if(state.GetString(nameof(scope)) is {} path) scope=new HistoryPath(path,state.GetBoolean(nameof(HistoryPath.Folder)));
        Run = state.GetBundle(nameof(Run));
        parentReading=Restore(state,nameof(parentReading));
    }
    private static HistoryPosition[] Restore(Bundle state,string key)=>state.GetString(key) is {} json?System.Text.Json.JsonSerializer.Deserialize<HistoryPosition[]>(json):null;
    internal Bundle Store()
    {
        var state = new Bundle();
        state.PutString(nameof(Show),Show); state.PutString(nameof(Period),Period); state.PutString(nameof(PairId),PairId); state.PutString(nameof(Search),Search);
        state.PutStringArray(nameof(Operations),[..Operations]); state.PutStringArray(nameof(Types),Types.Select(t=>t.ToString()).ToArray());
        if(LastDay is {} day)state.PutLong(nameof(LastDay),day.Ticks);
        state.PutString(nameof(Reading),System.Text.Json.JsonSerializer.Serialize(screen?.Saved??Reading));
        state.PutString(nameof(parentReading),System.Text.Json.JsonSerializer.Serialize(parentReading));
        if(scope!=null){state.PutString(nameof(scope),scope.Path); state.PutBoolean(nameof(HistoryPath.Folder),scope.Folder);}
        state.PutBundle(nameof(Run),Run); return state;
    }
    internal void Stop()
    {
        Reading=screen?.Saved??Reading;
        visible?.Cancel(); visible?.Dispose(); visible = null; screen = null;
    }
    internal void HostChanged(long value) => screen?.HostChanged(value);
    internal void Preview() => new ActivityScreen(ui,this,CancellationToken.None).BuildView();
    internal void Resume() { if (visible == null) Open(); }
    internal void Open()
    {
        Stop(); visible = CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        var token = visible.Token;
        screen = new ActivityScreen(ui,this,token); ui.Run(screen.Open,token);
    }
    internal void DrillDown(RunLine line, RunHistory run)
    {
        Stop(); parentReading = Reading; Reading = default;
        Run = new Bundle(); Run.PutString(nameof(RunLines.Pair),line.Pair); Run.PutString(nameof(RunLines.Log),line.Log);
        Run.PutString(nameof(RunHistory),System.Text.Json.JsonSerializer.Serialize(run));
        if (run.Outcome is not (RunHistory.Running or RunHistory.Unexpected) && line.RecordEnd is {} end) Run.PutLong(nameof(RunLines.End),end);
        Open(); ui.UpdateNavigation();
    }
    internal void LeavePeer()
    {
        Stop();
        if (Run != null) { Run = null; Reading = parentReading; }
    }
    internal void CloseDetail() { LeavePeer(); Open(); ui.UpdateNavigation(); }
    internal void Changed() { Stop(); Reading = default; Open(); ui.UpdateNavigation(); }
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
