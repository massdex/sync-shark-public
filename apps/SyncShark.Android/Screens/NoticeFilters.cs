using System;
using System.Collections.Generic;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Host.Presentation;
using static SyncShark.Android.Screens.Notices;

namespace SyncShark.Android.Screens;

/// <summary>Stages notice filters; counts and destructive set actions are never borrowed from a different scope.</summary>
internal sealed class NoticeFilters(ScreenActivity ui,Notices notices,IReadOnlyList<PairInfo> pairs)
{
    internal void Show()
    {
        var sheet=DetailSheet.Create(ui,T(ClientKey.ActivityFilters),out var form,out var actions);
        var filter=notices.filter;
        var search=EditorInput.Add(ui,form,T(ClientKey.NoticeSearch),notices.search ?? string.Empty);
        // Another device reports only its current notices.
        var view=ui.Away!=null ? null : Choice(form,ClientKey.ActivityShow,[T(ClientKey.NoticeShowCurrent),T(ClientKey.IgnoredRows)],notices.hidden ? 1 : 0);
        var options=pairs.Prepend(null).ToArray();
        var picker=Choice(form,ClientKey.Pair,options.Select(p=>p?.Definition.Name??T(ClientKey.AllPairs)).ToArray(),Array.FindIndex(options,p=>p?.Definition.Id==notices.Id));
        var counts=Column(form);
        var all=ui.GetString(Resource.String.all_choices);
        string?[] reasons=[null,..filter.Reasons.Select(r=>r.Code)], parts=[null,..filter.Characters.Select(c=>c.Code)];
        var reason=Choice(counts,ClientKey.NoticeReason,[ClientText.Format(ClientKey.NoticeChoice,all,NoticeOffer.Count(filter.Reasons)),
            ..filter.Reasons.Select(r=>NoticeFilter.ReasonLabel(r,ui.Words.Device))],Array.IndexOf(reasons,filter.Reason));
        var characters=Column(counts);
        var part=filter.Characters.Count==0 ? null : Choice(characters,ClientKey.NoticeCharacter,[all,..filter.Characters.Select(NoticeFilter.PartLabel)],Array.IndexOf(parts,filter.Part));
        // The counts belong to the scope they were read for, and the characters to its reason.
        bool Hidden()=>view?.Index==1;
        void ScopeChanged()=>counts.Visibility=options[picker.Index]?.Definition.Id==notices.Id && Hidden()==notices.hidden && search.Text==(notices.search??"")?ViewStates.Visible:ViewStates.Gone;
        if(view!=null)view.Changed+=ScopeChanged;
        picker.Changed+=ScopeChanged; search.TextChanged+=(_,_)=>ScopeChanged();
        reason.Changed+=()=>characters.Visibility=reasons[reason.Index]==filter.Reason?ViewStates.Visible:ViewStates.Gone;
        HistoryFilters.ClearHint(form,T(ClientKey.NoticeShowCurrent),T(ClientKey.AllPairs));
        DetailSheet.Pair(actions,T(ClientKey.ClearFilters),()=>{ sheet.Dismiss(); notices.ClearFilters(); },ui.GetString(Resource.String.apply_filters),()=>{
            sheet.Dismiss();
            var pair=options[picker.Index]; bool changedPair=notices.Id!=pair?.Definition.Id || notices.hidden!=Hidden();
            var chosen=reasons[reason.Index]; var character=part==null || chosen!=filter.Reason ? null : parts[part.Index];
            notices.pair=pair; notices.hidden=Hidden(); notices.search=string.IsNullOrEmpty(search.Text)?null:search.Text;
            if(changedPair)filter.Clear();
            else { filter.ChooseReason(chosen); filter.ChoosePart(character); }
            ui.Run(()=>notices.Load());
        });
        sheet.Show();
    }
    private EditorChoice Choice(LinearLayout form,ClientKey name,string[] labels,int initial)=>new(ui,form,T(name),labels,initial);
    private LinearLayout Column(LinearLayout form)
    {
        var column=new LinearLayout(ui){Orientation=Orientation.Vertical};
        form.AddView(column);
        return column;
    }
}
