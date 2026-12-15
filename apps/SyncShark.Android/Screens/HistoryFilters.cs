using System;
using System.Collections.Generic;
using System.Linq;
using Android.Widget;
using Android.Views;
using Google.Android.Material.Button;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Stages each query choice in the filter sheet; only Apply or Clear changes the feed.</summary>
internal sealed class HistoryFilters(Main ui, HistoryPage history)
{
    private static string T(ClientKey key)=>ClientText.Get(key);
    internal void Show()
    {
        var dialog=DetailSheet.Create(ui,T(ClientKey.ActivityFilters),out var form,out var actions);
        var search=EditorInput.Add(ui,form,T(ClientKey.ActivitySearch),history.Search);
        var show=Single(form,ClientKey.ActivityShow,new[]{(ActivityFilter.FileChanges,T(ClientKey.ActivityFileChanges)),(ActivityFilter.Runs,T(ClientKey.ActivityRuns)),(ActivityFilter.AllActivity,T(ClientKey.ActivityAll))},history.Show);
        var period=Single(form,ClientKey.ActivityPeriod,new[]{(ActivityFilter.Today,T(ClientKey.Today)),(ActivityFilter.SevenDays,T(ClientKey.ActivityWeek)),(ActivityFilter.ThirtyDays,T(ClientKey.ActivityMonth)),(ActivityFilter.Retention,ui.GetString(Resource.String.retained_history))},history.Period);
        var pairs=history.Pairs.Select(p=>(p.Definition.Id,p.Definition.Name)).ToList();
        // A targeted route can open this sheet before its pair definition arrives.
        if(history.PairId is {} target && !pairs.Any(p=>p.Id==target)) pairs.Add((target,target));
        pairs.Insert(0,(null,T(ClientKey.ActivityAllPairs)));
        var pair=Single(form,ClientKey.SelectedPairLabel,pairs,history.PairId);
        var ops=Multi(form,ClientKey.ActivityOperation,ActivityMatch.Operations.Where(o=>o.Key is not (nameof(ClientKey.FilterOnline) or nameof(ClientKey.KeepOnPc))).Select(o=>(o.Key,ClientText.Get(o.Key))),history.Operations);
        var types=Multi(form,ClientKey.FilterFileType,Enum.GetValues<FileGroup>().Select(v=>(v,ClientText.Get(nameof(FileGroup)+v))),history.Types);
        var clear=new MaterialButton(ui){Text=T(ClientKey.ClearFilters)};actions.AddView(clear);clear.Click+=(_,_)=>{dialog.Dismiss();history.Clear();};
        var apply=new MaterialButton(ui){Text=ui.GetString(Resource.String.apply_filters)};actions.AddView(apply);
        apply.Click+=(_,_)=>{history.LastDay=null;history.Show=show();history.Period=period();history.SelectPair(pair());history.Search=search.Text??string.Empty;history.Operations=ops;history.Types=types;dialog.Dismiss();history.Changed();};
        dialog.Show();

    }
    // Each query choice is a labelled row (the Settings choice row) showing its current value.
    private (View Row,Action<string> Show) Choice(LinearLayout form,ClientKey key) {
        var row=ui.LayoutInflater.Inflate(Resource.Layout.choice_row,form,false);form.AddView(row);
        row.FindViewById<TextView>(Resource.Id.row_title).Text=T(key);var value=row.FindViewById<TextView>(Resource.Id.row_detail);
        return (row,text=>{value.Text=text;row.ContentDescription=T(key)+ui.GetString(Resource.String.row_separator)+text;});
    }
    private Func<string> Single(LinearLayout form,ClientKey key,IEnumerable<(string Value,string Label)> options,string current) {
        var choices=options.ToArray();var (row,show)=Choice(form,key);
        var chosen=choices[Math.Max(Index.Start.Value,Array.FindIndex(choices,c=>c.Value==current))];show(chosen.Label);
        row.Click+=(_,_)=>ChoiceMenu.Show(row,choices,chosen.Value,value=>{chosen=choices.First(c=>c.Value==value);show(chosen.Label);});
        return ()=>chosen.Value;
    }
    private HashSet<TValue> Multi<TValue>(LinearLayout form,ClientKey key,IEnumerable<(TValue Value,string Label)> options,HashSet<TValue> current) {
        var choices=options.ToArray();var selected=new HashSet<TValue>(current);var (picker,show)=Choice(form,key);Refresh();
        picker.Click+=(_,_)=>{
            var context=new ContextThemeWrapper(ui,Resource.Style.ThemeOverlay_SyncShark_Popup);
            var menu=new ListPopupWindow(context){AnchorView=picker,Modal=true};
            var adapter=new ArrayAdapter<string>(context,global::Android.Resource.Layout.SimpleListItemMultipleChoice,choices.Select(c=>c.Label).ToArray());
            int width=picker.Width; View row=null;
            for(int i=0;i<adapter.Count;i++){row=adapter.GetView(i,row,form);row.Measure(0,0);width=Math.Max(width,row.MeasuredWidth);}
            menu.SetContentWidth(Math.Min(width,ui.Resources.DisplayMetrics.WidthPixels));menu.SetAdapter(adapter);
            menu.ItemClick+=(_,e)=>{var value=choices[e.Position].Value;if(!selected.Remove(value))selected.Add(value);Refresh();};
            menu.Show();menu.ListView.ChoiceMode=ChoiceMode.Multiple;
            for(int i=0;i<choices.Length;i++)menu.ListView.SetItemChecked(i,selected.Contains(choices[i].Value));
        };
        return selected;
        void Refresh()=>show(selected.Count==0?ui.GetString(Resource.String.all_choices):string.Join(ui.GetString(Resource.String.row_separator),choices.Where(c=>selected.Contains(c.Value)).Select(c=>c.Label)));
    }
}
