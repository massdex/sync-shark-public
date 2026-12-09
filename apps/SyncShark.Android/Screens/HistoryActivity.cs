using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Android.App;
using Android.OS;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Owns the native history navigation, filter selections and visible feed lifetime.</summary>
[Activity]
public sealed class HistoryActivity : ScreenActivity
{
    internal string Show = ActivityFilter.DefaultShow, Period = ActivityFilter.DefaultPeriod, PairId, Search = string.Empty;
    internal readonly HashSet<string> Operations = []; internal readonly HashSet<FileGroup> Types = [];
    internal List<PairInfo> Pairs = [];
    private ActivityScreen screen;
    private CancellationTokenSource visible;
    internal (int position, int Pages) Reading;
    protected override void OnCreate(Bundle state) {
        base.OnCreate(state);
        if (state == null) return;
        Show = state.GetString(nameof(Show)) ?? Show; Period = state.GetString(nameof(Period)) ?? Period;
        PairId = state.GetString(nameof(PairId)); Search = state.GetString(nameof(Search)) ?? string.Empty;
        Operations.UnionWith(state.GetStringArray(nameof(Operations)) ?? []);
        Types.UnionWith((state.GetStringArray(nameof(Types)) ?? []).Select(Enum.Parse<FileGroup>));
        Reading.position = state.GetInt(nameof(Reading.position)); Reading.Pages=state.GetInt(nameof(Reading.Pages));
    }
    protected override void OnSaveInstanceState(Bundle state) {
        base.OnSaveInstanceState(state);
        state.PutString(nameof(Show),Show); state.PutString(nameof(Period),Period); state.PutString(nameof(PairId),PairId); state.PutString(nameof(Search),Search);
        state.PutStringArray(nameof(Operations),[..Operations]); state.PutStringArray(nameof(Types),Types.Select(t=>t.ToString()).ToArray());
        state.PutInt(nameof(Reading.position),screen?.Position ?? Reading.position); state.PutInt(nameof(Reading.Pages),Reading.Pages);
    }
    protected override void OnStart() { base.OnStart(); Open(); }
    protected override void OnStop() { Reading.position = screen?.Position ?? Reading.position; Stop(); base.OnStop(); }
    private void Stop() { visible?.Cancel(); visible?.Dispose(); visible = null; }
    private void Open() {
        Stop(); visible = CancellationTokenSource.CreateLinkedTokenSource(Token);
        screen = new ActivityScreen(this,visible.Token); Run(()=>screen.Open(Reading.position),visible.Token);
    }
    internal void Refresh() { Reading.position=screen.Position; Open(); }
    private void Changed() { Reading = default; Open(); }
    internal void Filters() {
        var keys = new[]{"ActivityShow","ActivityPeriod","SelectedPairLabel","ActivityOperation","FilterFileType","ActivitySearch","ClearFilters"};
        Pick(ClientText.Get("ActivityFilters"), keys.Select(ClientText.Get).ToArray(), i => {
            switch (keys[i]) {
                case "ActivityShow": Option(keys[i],[ActivityFilter.DefaultShow,"Runs","AllActivity"],["ActivityFileChanges","ActivityRuns","ActivityAll"],v=>Show=v); break;
                case "ActivityPeriod": Option(keys[i],[ActivityFilter.DefaultPeriod,"SevenDays","ThirtyDays"],["Today","ActivityWeek","ActivityMonth"],v=>Period=v); break;
                case "SelectedPairLabel": Pick(ClientText.Get(keys[i]),[ClientText.Get("ActivityAllPairs"),..Pairs.Select(p=>p.Definition.Name)],n=>{ PairId=n==0?null:Pairs[n-1].Definition.Id; Changed(); }); break;
                case "ActivityOperation": Multi(keys[i],ActivityMatch.Operations.Select(o=>o.Key).Where(k=>k!="FilterOnline").ToArray(), Operations,ClientText.Get); break;
                case "FilterFileType": Multi(keys[i],Enum.GetValues<FileGroup>(),Types,t=>ClientText.Get("FileGroup"+t)); break;
                case "ActivitySearch": var input = new EditText(this){Text=Search}; input.SetSingleLine(true);
                    new AlertDialog.Builder(this).SetTitle(ClientText.Get(keys[i])).SetView(input).SetNegativeButton(Resource.String.cancel,(_,_)=>{})
                        .SetPositiveButton(global::Android.Resource.String.Ok,(_,_)=>{Search=input.Text; Changed();}).Show(); break;
                default: Show=ActivityFilter.DefaultShow; Period=ActivityFilter.DefaultPeriod; PairId=null; Search=string.Empty; Operations.Clear(); Types.Clear(); Changed(); break;
            }
        });
    }
    private void Option(string title,string[] values,string[] labels,Action<string> select) => Pick(ClientText.Get(title),labels.Select(ClientText.Get).ToArray(),i=>{select(values[i]); Changed();});
    private void Pick(string title,string[] labels,Action<int> select) => new AlertDialog.Builder(this).SetTitle(title).SetItems(labels,(_,e)=>select(e.Which)).SetNegativeButton(Resource.String.cancel,(_,_)=>{}).Show();
    private void Multi<T>(string key,T[] values,HashSet<T> selected,Func<T,string> label) {
        var draft = new HashSet<T>(selected);
        new AlertDialog.Builder(this).SetTitle(ClientText.Get(key)).SetMultiChoiceItems(values.Select(label).ToArray(),values.Select(selected.Contains).ToArray(),(_,e)=>{
            if (e.IsChecked) draft.Add(values[e.Which]); else draft.Remove(values[e.Which]); })
            .SetNegativeButton(Resource.String.cancel,(_,_)=>{}).SetPositiveButton(global::Android.Resource.String.Ok,(_,_)=>{selected.Clear(); selected.UnionWith(draft); Changed();}).Show();
    }
}
