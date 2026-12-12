using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Dialog;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Shows the current, host-filtered notice page and its admitted actions.</summary>
internal sealed class Notices(ScreenActivity ui)
{
    internal readonly NoticeFilter filter = new();
    internal PairInfo pair;
    internal bool hidden, working;
    internal string search;
    internal BottomSheetDialog overlay;
    private View body;
    private IReadOnlyList<PairInfo> availablePairs;
    private string initialPair, next;
    private NoticeActions actions;
    private StableRows<(string,string,string,bool),ItemInfo> items;
    internal bool RowsReady=>body.FindViewById(Resource.Id.notice_filter).Enabled;
    internal string Id => pair.Definition.Id;
    internal static string T(ClientKey key) => ClientText.Get(key);
    internal async Task Show()
    {
        body=ui.LayoutInflater.Inflate(Resource.Layout.notices_sheet,null);
        overlay=new BottomSheetDialog(ui); DetailSheet.SetContent(overlay,body);
        var sheet=(View)body.Parent;
        var layout=sheet.LayoutParameters; layout.Height=ViewGroup.LayoutParams.MatchParent; sheet.LayoutParameters=layout;
        actions=new NoticeActions(ui,this);
        var column=body.FindViewById<LinearLayout>(Resource.Id.notice_items);var template=new NoticeRows(ui,this,actions,column);
        items=new(column,i=>(Id,i.Path,i.Code,hidden),template.Create,template.Bind);
        body.FindViewById(Resource.Id.notice_filter).Click+=(_,_)=>{if(!working)new NoticeFilters(ui,this,ui.Snapshot.Items ?? availablePairs).Show();};
        body.FindViewById(Resource.Id.notice_bulk).Click+=(_,_)=>{if(!working)actions.Menu(body.FindViewById(Resource.Id.notice_bulk),null);};
        body.FindViewById<Button>(Resource.Id.notice_next).Text=T(ClientKey.NoticeNextPage);
        body.FindViewById(Resource.Id.notice_next).Click+=(_,_)=>{if(!working && next!=null)ui.Run(()=>Load(next));};
        body.FindViewById(Resource.Id.notice_retry_read).Click+=(_,_)=>{if(!working)ui.Run(()=>Load());};
        body.FindViewById(Resource.Id.notice_close).Click+=(_,_)=>overlay.Dismiss();
        overlay.Show(); overlay.Behavior.State=BottomSheetBehavior.StateExpanded;
        await Load();
    }
    internal void Choose(string title,string[] labels,Action<int> chosen) => DetailSheet.Confirmation(ui).SetTitle(title)
        .SetItems(labels,(_,e)=>chosen(e.Which)).SetNegativeButton(Resource.String.cancel,(_,_)=>{}).Show();
    internal Task<List<ItemInfo>> All(ItemList input) => ui.Host.Rows<ItemInfo>(ScreenHost.Method(nameof(ItemList)),after=>input with { After=after });
    internal async Task Load(string after=null,string result=null)
    {
        if(!overlay.IsShowing)return;
        ShowPending();
        try {
            if (pair==null) {
                availablePairs=ui.Snapshot.Items ?? await ui.Host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),after=>new PageFrom(after));
                if(!overlay.IsShowing)return;
                pair=availablePairs.FirstOrDefault(p=>p.Notices>0) ?? availablePairs.FirstOrDefault();
                if(pair==null){ShowMessage(T(ClientKey.EmptyNotices));return;}
                initialPair=Id;
            }
            var reasons=await All(NoticeFilter.Summary(Id,hidden,search));
            var parts=filter.ReadsCharacters ? await All(NoticeFilter.CharacterSummary(Id,hidden,search)) : [];
            var rows=ScreenHost.Value<Page<ItemInfo>>(await ui.Host.Call(ScreenHost.Method(nameof(ItemList)),filter.Page(Id,hidden,after,search)));
            if(!overlay.IsShowing)return;
            filter.Show([..reasons],NoticeFilter.WindowsParts(parts)); Paint(rows,result);
        } catch(Exception e) when(e is WarningException or JsonException or InvalidOperationException or IOException) {
            if(!overlay.IsShowing)return;
            ShowMessage(e is WarningException ? e.Message : T(ClientKey.NoticeUnreadable));
            body.FindViewById(Resource.Id.notice_retry_read).Visibility=ViewStates.Visible;
        }
    }
    private void ShowPending()
    {
        ShowMessage(T(ClientKey.LoadingRows));
        body.FindViewById(Resource.Id.notice_progress).Visibility=ViewStates.Visible;
        body.FindViewById(Resource.Id.notice_filter).Enabled=false;
        body.FindViewById(Resource.Id.notice_bulk).Visibility=ViewStates.Gone;
        body.FindViewById(Resource.Id.notice_next).Visibility=ViewStates.Gone;
        body.FindViewById(Resource.Id.notice_retry_read).Visibility=ViewStates.Gone;
    }
    private void ShowMessage(string text)
    {
        body.FindViewById(Resource.Id.notice_progress).Visibility=ViewStates.Gone;
        body.FindViewById<TextView>(Resource.Id.notice_feedback).Text=text;
    }
    private void Paint(Page<ItemInfo> rows,string result)
    {
        ShowMessage(string.Join(Environment.NewLine,new[]{result,rows.Items.Count==0?T(ClientKey.EmptyNotices):null}.Where(s=>s!=null)));
        body.FindViewById<TextView>(Resource.Id.notice_scope).Text=string.Join(ui.GetString(Resource.String.row_separator),pair.Definition.Name,T(hidden?ClientKey.IgnoredRows:ClientKey.NoticeShowCurrent));
        var funnel=body.FindViewById<ImageButton>(Resource.Id.notice_filter); funnel.Enabled=true;
        bool active=filter.Active || hidden || !string.IsNullOrEmpty(search) || Id!=initialPair;
        funnel.SetImageResource(active?Resource.Drawable.ic_filter_active:Resource.Drawable.ic_filter);
        funnel.ContentDescription=active?ui.GetString(Resource.String.filters_active):T(ClientKey.ActivityFilters);
        var bulk=body.FindViewById(Resource.Id.notice_bulk);
        bulk.ContentDescription=string.Format(ui.GetString(Resource.String.bulk_actions),NoticeOffer.Count(filter.Scope));
        bulk.Visibility=actions.Offered(null).Length==0?ViewStates.Gone:ViewStates.Visible;
        next=rows.Next; body.FindViewById(Resource.Id.notice_next).Visibility=next==null?ViewStates.Gone:ViewStates.Visible;
        items.Update(rows.Items);
    }
}
