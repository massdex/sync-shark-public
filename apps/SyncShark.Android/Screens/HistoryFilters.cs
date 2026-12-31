using System;
using System.Collections.Generic;
using System.Linq;
using Android.Widget;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Stages each query choice in the filter sheet; only Apply or Clear changes the feed.</summary>
internal sealed class HistoryFilters(Main ui, HistoryPage history)
{
    private static string T(ClientKey key)=>ClientText.Get(key);
    internal static (string Id,string Label)[] Shows=>[(ActivityFilter.FileChanges,T(ClientKey.ActivityFileChanges)),(ActivityFilter.Runs,T(ClientKey.ActivityRuns)),(ActivityFilter.AllActivity,T(ClientKey.ActivityAll))];
    internal static (string Id,string Label)[] Periods(Main ui)=>[(ActivityFilter.Today,T(ClientKey.Today)),(ActivityFilter.SevenDays,T(ClientKey.ActivityWeek)),(ActivityFilter.ThirtyDays,T(ClientKey.ActivityMonth)),
        (ActivityFilter.Retention,ui.GetString(Resource.String.retained_history))];
    internal static (string Id,string Label)[] Kinds=>ActivityMatch.Operations.Where(o=>o.Key is not (nameof(ClientKey.FilterOnline) or nameof(ClientKey.KeepOnDevice))).Select(o=>(o.Key,ClientText.Get(o.Key))).ToArray();
    internal void Show()
    {
        var sheet=DetailSheet.Create(ui,T(ClientKey.ActivityFilters),out var form,out var actions);
        var search=EditorInput.Add(ui,form,T(ClientKey.ActivitySearch),history.Search);
        var show=One(form,ClientKey.ActivityShow,Shows,history.Show);
        var period=One(form,ClientKey.ActivityPeriod,Periods(ui),history.Period);
        List<(string? Id,string Name)> pairs=[(null,T(ClientKey.AllPairs)),..history.Pairs.Select(p=>(p.Definition.Id,p.Definition.Name))];
        // A targeted route can open this sheet before its pair definition arrives.
        if(history.PairId is {} target && !pairs.Any(p=>p.Id==target)) pairs.Add((target,target));
        var pair=One(form,ClientKey.Pair,pairs.ToArray(),history.PairId);
        var kinds=EditorChoice.Many(ui,form,T(ClientKey.ActivityOperation),Kinds,history.Operations);
        var types=EditorChoice.Many(ui,form,T(ClientKey.FilterFileType),Enum.GetNames<FileGroup>().Select(name=>(name,ClientText.Get(nameof(FileGroup)+name))).ToArray(),
            history.Types.Select(type=>type.ToString()).ToHashSet());
        var all=ui.GetString(Resource.String.all_choices);
        string All(ClientKey choice)=>string.Format(ui.GetString(Resource.String.pair_action),T(choice),all);
        ClearHint(form,T(ClientKey.Today),T(ClientKey.ActivityFileChanges),T(ClientKey.AllPairs),All(ClientKey.ActivityOperation),All(ClientKey.FilterFileType));
        var still=ui.StillShown();
        DetailSheet.Pair(actions,T(ClientKey.ClearFilters),()=>{sheet.Dismiss();if(still())history.Clear();},ui.GetString(Resource.String.apply_filters),()=>{
            sheet.Dismiss();if(!still())return;
            history.LastDay=null;history.Show=show();history.Period=period();history.SelectPair(pair());history.Search=search.Text??string.Empty;
            history.Operations=kinds();history.Types=types().Select(Enum.Parse<FileGroup>).ToHashSet();
            history.Changed();
        });
        sheet.Show();
    }
    private Func<TId> One<TId>(LinearLayout form,ClientKey name,(TId Id,string Label)[] options,TId current)
    {
        var choice=new EditorChoice(ui,form,T(name),options.Select(o=>o.Label).ToArray(),Array.FindIndex(options,o=>Equals(o.Id,current)));
        return ()=>options[choice.Index].Id;
    }
    /// <summary>Says what a filter sheet returns to when its filters are cleared.</summary>
    internal static void ClearHint(LinearLayout form,params string[] defaults)=>ActivityView.Paragraph(form,ClientText.Format(ClientKey.ClearFiltersHint,string.Join(", ",defaults)),true);
}
