using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomSheet;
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
    private (string Pair,string After)? next;
    private ((string Pair,string After)? cursor,string result) page;
    private (CancellationTokenSource Source,IReadOnlyList<PairInfo> Pairs) reading;
    internal CancellationTokenSource live=>reading.Source;
    internal NoticeRows.Target[] scope=[];
    private NoticeActions actions;
    private NoticeRows items;
    private ListView list;
    internal bool RowsReady=>body.FindViewById(Resource.Id.notice_filter).Enabled;
    internal string Id => pair?.Definition.Id;
    /// <summary>A view of the open sheet, over which a message can stand.</summary>
    internal View Sheet => body;
    internal static string T(ClientKey key) => ClientText.Get(key);
    internal async Task Show()
    {
        body=ui.LayoutInflater.Inflate(Resource.Layout.notices_sheet,null);
        overlay=new BottomSheetDialog(ui); DetailSheet.SetContent(overlay,body);
        var sheet=(View)body.Parent;
        var layout=sheet.LayoutParameters; layout.Height=ViewGroup.LayoutParams.MatchParent; sheet.LayoutParameters=layout;
        actions=new NoticeActions(ui,this);
        list=body.FindViewById<ListView>(Resource.Id.notice_items);
        list.Adapter=items=new NoticeRows(ui,this,actions);
        body.FindViewById(Resource.Id.notice_filter).Click+=(_,_)=>{if(!working)new NoticeFilters(ui,this,ui.Snapshot.Items ?? availablePairs).Show();};
        body.FindViewById(Resource.Id.notice_bulk).Click+=(_,_)=>{if(!working)actions.Menu(body.FindViewById(Resource.Id.notice_bulk),null);};
        body.FindViewById<Button>(Resource.Id.notice_next).Text=T(ClientKey.NoticeNextPage);
        body.FindViewById(Resource.Id.notice_next).Click+=(_,_)=>{if(!working && next!=null)ui.Run(()=>Load(next));};
        body.FindViewById<TextView>(Resource.Id.notice_title).Text=T(ClientKey.Notices);
        body.FindViewById<Button>(Resource.Id.notice_retry_read).Text=T(ClientKey.Refresh);
        body.FindViewById(Resource.Id.notice_retry_read).Click+=(_,_)=>{if(!working)ui.Run(()=>Load());};
        var close=body.FindViewById<ImageButton>(Resource.Id.notice_close);
        close.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Close));
        close.Click+=(_,_)=>overlay.Dismiss();
        overlay.Show();
        ui.CurrentNotices=this;
        await Load();
    }
    internal void Choose(string title,string[] labels,Action<int> chosen) => DetailSheet.Confirmation(ui).SetTitle(title)
        .SetItems(labels,chosen).SetNegativeButton(T(ClientKey.Cancel),(_,_)=>{}).Show();
    internal void ClearFilters()
    {
        pair=null; hidden=false; search=null; filter.Clear();
        ui.Run(()=>Load());
    }
    private bool InScope(PairInfo owner) => Id==null || owner.Definition.Id==Id;
    internal void PairsChanged(ScreenHost host=null)
    {
        if(!overlay.IsShowing || working || !RowsReady || availablePairs==null)return;
        IEnumerable<(string,string,long?)> Status(IReadOnlyList<PairInfo> pairs) =>
            pairs.Where(InScope).Select(p=>(p.Definition.Id,p.Definition.LastError,p.Notices));
        // Compare with the requested status: a change back to the displayed count also supersedes it.
        var pairs=ui.Snapshot.Items;
        var previous=live is { IsCancellationRequested:false } ? reading.Pairs : availablePairs;
        if(Status(previous).SequenceEqual(Status(pairs)))return;
        live?.Cancel();
        var source=CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        reading=(source,pairs);
        ui.Run(()=>Load(page.cursor,page.result,refresh:source,host:host ?? new ScreenHost(source.Token)),source.Token);
    }
    internal async Task Load((string Pair,string After)? cursor=null,string result=null,PairInfo changed=null,CancellationTokenSource refresh=null,ScreenHost host=null)
    {
        if(!overlay.IsShowing)return;
        if(refresh==null) {
            live?.Cancel();
            ShowPending();
        }
        try {
            var pairs=ui.Snapshot.Items ?? await ui.Host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),after=>new PageFrom(after));
            // A closed sheet reads no further pair.
            var owners=pairs.Where(InScope).Select(p=>p.Definition.Id==changed?.Definition.Id?changed:p).TakeWhile(_=>overlay.IsShowing);
            var source=host ?? ui.Host;
            // Call throws the reason of a refused read, and the host has its own cancellation. So a reply given back as failed is one that is no list.
            var read=await NoticePages.Read(async (query,_)=>new ApiResult(ApiResult.Ok,await source.Call(ScreenHost.Method(nameof(ItemList)),query)),
                owners,filter.Page(string.Empty,hidden,null,search),hidden,filter.ReadsCharacters,cursor,ScreenHost.PageSize,default);
            if(read.Failed!=null)throw new JsonException();
            if(!overlay.IsShowing || refresh?.IsCancellationRequested==true)return;
            next=read.Next;
            var reasons=Targets(read.Reasons); var parts=Targets(read.Parts);
            filter.Show(Totals(reasons),Totals(parts));
            // The pair's own notice counts in the filter, but has no actions.
            scope=(filter.Part==null?reasons:parts).Where(t=>t.Item.Actions!=null && (filter.Group==null || t.Item.Code==filter.Group)).ToArray();
            availablePairs=pairs;
            page=(cursor,result);
            Paint(Targets(read.Rows),result);
        } catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            if(!overlay.IsShowing || refresh?.IsCancellationRequested==true)return;
            if(refresh!=null)ShowPending();
            var failure=LogFiles.Report(nameof(Notices),e);
            // Instead of the general sentence the sheet names what it could not read, as Windows does.
            if(failure==InlineFolderLoad.General)failure=T(ClientKey.NoticeUnreadable);
            ShowMessage(result==null?failure:ClientText.Format(ClientKey.HomeDetailPair,result,failure));
            body.FindViewById(Resource.Id.notice_retry_read).Visibility=ViewStates.Visible;
        } finally {
            if(refresh!=null) {
                if(live==refresh)reading=default;
                refresh.Dispose();
            }
        }
    }
    private static NoticeRows.Target[] Targets(IEnumerable<(PairInfo Owner,ItemInfo Item)> found) =>
        found.Select(t=>new NoticeRows.Target(t.Owner,t.Item)).ToArray();
    private static ItemInfo[] Totals(IEnumerable<NoticeRows.Target> entries) =>
        entries.GroupBy(t=>t.Item.Code,t=>t.Item).Select(group=>group.First() with {Count=NoticeOffer.Count(group)}).ToArray();
    private void ShowPending()
    {
        ShowMessage(T(ClientKey.LoadingRows));
        body.FindViewById(Resource.Id.notice_progress).Visibility=ViewStates.Visible;
        body.FindViewById(Resource.Id.notice_filter).Enabled=false;
        body.FindViewById(Resource.Id.notice_bulk).Visibility=ViewStates.Gone;
        body.FindViewById(Resource.Id.notice_next).Visibility=ViewStates.Gone;
        body.FindViewById(Resource.Id.notice_retry_read).Visibility=ViewStates.Gone;
    }
    internal void ShowMessage(string text)
    {
        body.FindViewById(Resource.Id.notice_progress).Visibility=ViewStates.Gone;
        body.FindViewById<TextView>(Resource.Id.notice_feedback).Text=text;
    }
    private void Paint(NoticeRows.Target[] rows,string result)
    {
        ShowMessage(result);
        ShowNothing(rows.Length==0);
        long count=NoticeOffer.Count(filter.Scope);
        body.FindViewById<TextView>(Resource.Id.notice_scope).Text=string.Join(ui.GetString(Resource.String.row_separator),
            hidden?T(ClientKey.IgnoredRows):count==1?T(ClientKey.OneCurrentNotice):ClientText.Format(ClientKey.NoticeOpenForPair,count),pair?.Definition.Name??T(ClientKey.AllPairs));
        var funnel=body.FindViewById<ImageButton>(Resource.Id.notice_filter); funnel.Enabled=true;
        bool active=filter.Active || hidden || !string.IsNullOrEmpty(search) || Id!=null;
        funnel.SetImageResource(active?Resource.Drawable.ic_filter_active:Resource.Drawable.ic_filter);
        funnel.ContentDescription=active?ui.GetString(Resource.String.filters_active):T(ClientKey.ActivityFilters);
        var bulk=body.FindViewById(Resource.Id.notice_bulk);
        bulk.ContentDescription=string.Format(ui.GetString(Resource.String.bulk_actions),NoticeOffer.Count(scope.Select(t=>t.Item)));
        bulk.Visibility=actions.Offered(null).Length==0?ViewStates.Gone:ViewStates.Visible;
        body.FindViewById(Resource.Id.notice_next).Visibility=next==null?ViewStates.Gone:ViewStates.Visible;
        items.Update(list,rows);
    }
    // A pair chosen by the page behind the sheet is no filter that hides notices of that pair.
    private void ShowNothing(bool empty)
    {
        var place=body.FindViewById<FrameLayout>(Resource.Id.notice_empty);
        place.RemoveAllViews();
        list.Visibility=empty ? ViewStates.Gone : ViewStates.Visible;
        place.Visibility=empty ? ViewStates.Visible : ViewStates.Gone;
        if(!empty) return;
        bool filtered=filter.Active || hidden || !string.IsNullOrEmpty(search);
        EmptyState.Show(place,T(filtered ? ClientKey.ActivityNoMatch : ClientKey.EmptyNotices),action:filtered ? T(ClientKey.ClearFilters) : null,act:ClearFilters);
    }
}
