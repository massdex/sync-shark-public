using System;
using System.Collections.Generic;
using System.Linq;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Chip;
using SyncShark.Cli.Shared.Api;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using SyncShark.Host.Presentation;
using static SyncShark.Android.Screens.Notices;

namespace SyncShark.Android.Screens;

/// <summary>Stages notice filters; counts and destructive set actions are never borrowed from a different scope.</summary>
internal sealed class NoticeFilters(ScreenActivity ui,Notices notices,IReadOnlyList<PairInfo> pairs)
{
    internal void Show()
    {
        var sheet=DetailSheet.Create(ui,T(ClientKey.ActivityFilters),out var form,out var actions);
        var search=EditorInput.Add(ui,form,T(ClientKey.NoticeSearch),notices.search);
        bool hidden=notices.hidden; string reason=notices.filter.Reason, part=notices.filter.Part;
        var counts=new LinearLayout(ui){Orientation=Orientation.Vertical};var characters=new LinearLayout(ui){Orientation=Orientation.Vertical};
        var options=pairs.Prepend(null).ToArray();
        var picker=new EditorChoice(ui,form,T(ClientKey.SelectedPairLabel),options.Select(p=>p?.Definition.Name??T(ClientKey.ActivityAllPairs)).ToArray(),
            Array.FindIndex(options,p=>p?.Definition.Id==notices.Id));
        void ScopeChanged() { counts.Visibility=options[picker.Index]?.Definition.Id==notices.Id && hidden==notices.hidden && search.Text==(notices.search??"")?ViewStates.Visible:ViewStates.Gone; }
        picker.Changed+=ScopeChanged;
        Group(form,T(ClientKey.Notices),new[]{(false,T(ClientKey.NoticeShowCurrent)),(true,T(ClientKey.IgnoredRows))},v=>v==hidden,v=>{hidden=v;ScopeChanged();});
        search.TextChanged+=(_,_)=>ScopeChanged();form.AddView(counts);
        var all=ui.GetString(Resource.String.all_choices);
        var total=ClientText.Format(ClientKey.NoticeChoice,all,NoticeOffer.Count(notices.filter.Reasons));
        Group(counts,T(ClientKey.NoticeReason),new[]{((string)null,total)}.Concat(notices.filter.Reasons.Select(v=>(v.Code,NoticeFilter.ReasonLabel(v,DeviceWords.Device,DeviceWords.Bin)))),
            v=>v==reason,v=>{if(reason!=v)part=null;reason=v;characters.Visibility=v==notices.filter.Reason?ViewStates.Visible:ViewStates.Gone;});
        counts.AddView(characters);
        if(notices.filter.Characters.Count!=0)Group(characters,T(ClientKey.NoticeCharacter),new[]{((string)null,all)}.Concat(notices.filter.Characters.Select(v=>(v.Code,NoticeFilter.PartLabel(v)))),v=>v==part,v=>part=v);
        var clear=new MaterialButton(ui){Text=T(ClientKey.ClearFilters)};actions.AddView(clear);
        clear.Click+=(_,_)=>{sheet.Dismiss();notices.pair=null;notices.hidden=false;notices.search=null;notices.filter.Clear();Refresh();};
        var apply=new MaterialButton(ui){Text=ui.GetString(Resource.String.apply_filters)};actions.AddView(apply);
        apply.Click+=(_,_)=>{
            sheet.Dismiss();var pair=options[picker.Index];bool changedPair=notices.Id!=pair?.Definition.Id || notices.hidden!=hidden;
            notices.pair=pair;notices.hidden=hidden;notices.search=string.IsNullOrEmpty(search.Text)?null:search.Text;
            if(changedPair)notices.filter.Clear();
            else {notices.filter.ChooseReason(reason);notices.filter.ChoosePart(part);}
            Refresh();
        };
        sheet.Show();
    }
    private void Refresh() => ui.Run(()=>notices.Load());
    private void Group<T>(LinearLayout form,string label,IEnumerable<(T value,string text)> values,Func<T,bool> selected,Action<T> select)
    {
        ui.Label(label,form);var chips=new ChipGroup(ui){SingleSelection=true,SelectionRequired=true};form.AddView(chips);
        foreach(var (value,text) in values){
            var chip=new Chip(ui){Text=text,Checkable=true};chips.AddView(chip);chip.Checked=selected(value);
            chip.CheckedChange+=(_,e)=>{if(e.IsChecked)select(value);};
        }
    }
}
