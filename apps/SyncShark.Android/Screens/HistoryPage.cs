using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Android.OS;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Chip;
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
    internal void SearchFor(string text,int cursor)
    {
        scope=null; Search=text; Stop(); Reading=default; Open(cursor); ui.UpdateNavigation();
    }
    internal void Target(string pair,string path,bool folder)
    {
        Run=null; Reading=default; Show=ActivityFilter.DefaultShow; Period=ActivityFilter.Retention; PairId=pair;
        scope=string.IsNullOrEmpty(path)?null:new HistoryPath(path,folder); Search=folder?string.Empty:path ?? string.Empty;
        Operations.Clear(); Types.Clear();
    }
    internal HashSet<string> Operations = []; internal HashSet<FileGroup> Types = [];
    internal IReadOnlyList<PairInfo> Pairs = [];
    internal (int position, int Pages) Reading;
    private (int position, int Pages) parentReading;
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
        Reading = (state.GetInt(nameof(Reading.position)),state.GetInt(nameof(Reading.Pages)));
        if(state.GetString(nameof(scope)) is {} path) scope=new HistoryPath(path,state.GetBoolean(nameof(HistoryPath.Folder)));
        Run = state.GetBundle(nameof(Run));
        parentReading = (state.GetInt(nameof(parentReading)),state.GetInt(nameof(parentReading)+nameof(Reading.Pages)));
    }
    internal Bundle Store()
    {
        var state = new Bundle();
        state.PutString(nameof(Show),Show); state.PutString(nameof(Period),Period); state.PutString(nameof(PairId),PairId); state.PutString(nameof(Search),Search);
        state.PutStringArray(nameof(Operations),[..Operations]); state.PutStringArray(nameof(Types),Types.Select(t=>t.ToString()).ToArray());
        state.PutInt(nameof(Reading.position),screen?.Position ?? Reading.position); state.PutInt(nameof(Reading.Pages),Reading.Pages);
        state.PutInt(nameof(parentReading),parentReading.position); state.PutInt(nameof(parentReading)+nameof(Reading.Pages),parentReading.Pages);
        if(scope!=null){state.PutString(nameof(scope),scope.Path); state.PutBoolean(nameof(HistoryPath.Folder),scope.Folder);}
        state.PutBundle(nameof(Run),Run); return state;
    }
    internal void Stop()
    {
        Reading.position = screen?.Position ?? Reading.position;
        visible?.Cancel(); visible?.Dispose(); visible = null; screen = null;
    }
    internal void HostChanged(long value) => screen?.HostChanged(value);
    internal void Preview() => new ActivityScreen(ui,this,CancellationToken.None).BuildView(null);
    internal void Resume() { if (visible == null) Open(); }
    internal void Open(int? searchCursor=null)
    {
        Stop(); visible = CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        var token = visible.Token;
        screen = new ActivityScreen(ui,this,token); ui.Run(()=>screen.Open(Reading.position,searchCursor),token);
    }
    internal void DrillDown(RunLine line, RunHistory run)
    {
        Stop(); parentReading = Reading; Reading = default;
        Run = new Bundle(); Run.PutString(nameof(RunLines.Pair),line.Pair); Run.PutString(nameof(RunLines.Log),line.Log);
        Run.PutLong(nameof(RunLines.Since),run.Start.UtcTicks);
        if (run.Outcome is not (RunHistory.Running or RunHistory.Unexpected) && line.At is {} at) Run.PutLong(nameof(RunLines.Until),at.AddTicks(1).UtcTicks);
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
        Show = ActivityFilter.DefaultShow; Period = ActivityFilter.DefaultPeriod; PairId = null; scope=null; Search = string.Empty;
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
    internal void AddControls()
    {
        var segment = ui.LayoutInflater.Inflate(Resource.Layout.activity_modes, ui.Page, false);
        var group = segment.FindViewById<MaterialButtonToggleGroup>(Resource.Id.activity_modes);
        foreach (var (id,value,key) in new[] { (Resource.Id.mode_files,ActivityFilter.DefaultShow,ClientKey.ActivityFileChanges),
            (Resource.Id.mode_runs,ActivityFilter.Runs,ClientKey.ActivityRuns), (Resource.Id.mode_all,nameof(ClientKey.AllActivity),ClientKey.ActivityAll) }) {
            var button = group.FindViewById<MaterialButton>(id); button.Text = ClientText.Get(key);
            if (value == Show) group.Check(id);
            button.Click += (_,_)=> { if (Show != value) { Show=value; Changed(); } };
        }
        ui.Page.AddView(segment);
        var chips = new ChipGroup(ui);
        void Applied(string text, Action clear) {
            var chip = new Chip(ui) { Text=text, CloseIconVisible=true, Clickable=true };
            chip.Click += (_,_)=>{clear(); Changed();}; chips.AddView(chip);
        }
        if (Period == ActivityFilter.Retention) Applied(ui.GetString(Resource.String.retained_history),()=>Period=ActivityFilter.DefaultPeriod);
        else if (Period != ActivityFilter.DefaultPeriod) Applied(ClientText.Get(Period=="SevenDays"?ClientKey.ActivityWeek:ClientKey.ActivityMonth),()=>Period=ActivityFilter.DefaultPeriod);
        if (PairId != null) Applied(Pairs.FirstOrDefault(p=>p.Definition.Id==PairId)?.Definition.Name ?? ClientText.Get(ClientKey.SelectedPairLabel),()=>{PairId=null;scope=null;});
        if (scope?.Folder==true) Applied(scope.Path,()=>{scope=null; Search=string.Empty;});
        foreach (var op in Operations) Applied(ClientText.Get(op),()=>Operations.Remove(op));
        foreach (var type in Types) Applied(ClientText.Get(nameof(FileGroup)+type),()=>Types.Remove(type));
        if (chips.ChildCount != 0) ui.Page.AddView(chips);
    }
}
