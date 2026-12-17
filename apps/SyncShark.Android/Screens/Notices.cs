using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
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
    internal CancellationTokenSource live;
    internal NoticeRows.Target[] scope=[];
    private NoticeActions actions;
    private NoticeRows items;
    private ListView list;
    internal bool RowsReady=>body.FindViewById(Resource.Id.notice_filter).Enabled;
    internal string Id => pair?.Definition.Id;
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
        body.FindViewById(Resource.Id.notice_retry_read).Click+=(_,_)=>{if(!working)ui.Run(()=>Load());};
        body.FindViewById(Resource.Id.notice_close).Click+=(_,_)=>overlay.Dismiss();
        overlay.Show();
        ui.CurrentNotices=this;
        await Load();
    }
    internal void Choose(string title,string[] labels,Action<int> chosen) => DetailSheet.Confirmation(ui).SetTitle(title)
        .SetItems(labels,chosen).SetNegativeButton(Resource.String.cancel,(_,_)=>{}).Show();
    private bool InScope(PairInfo owner) => Id==null || owner.Definition.Id==Id;
    internal void PairsChanged()
    {
        if(!overlay.IsShowing || working || !RowsReady || live!=null || availablePairs==null)return;
        IEnumerable<(string,string,long?)> Status(IReadOnlyList<PairInfo> pairs) =>
            pairs.Where(InScope).Select(p=>(p.Definition.Id,p.Definition.LastError,p.Notices));
        if(Status(availablePairs).SequenceEqual(Status(ui.Snapshot.Items)))return;
        var source=live=CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        ui.Run(()=>Load(page.cursor,page.result,refresh:source),source.Token);
    }
    internal async Task Load((string Pair,string After)? cursor=null,string result=null,PairInfo changed=null,CancellationTokenSource refresh=null)
    {
        if(!overlay.IsShowing)return;
        if(refresh==null) {
            live?.Cancel();
            ShowPending();
        }
        try {
            var pairs=ui.Snapshot.Items ?? await ui.Host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),after=>new PageFrom(after));
            var owners=pairs.Where(InScope).Select(p=>p.Definition.Id==changed?.Definition.Id?changed:p);
            var (rows,reasons,parts,continuation)=await Read(owners,cursor,refresh);
            if(!overlay.IsShowing || refresh?.IsCancellationRequested==true)return;
            next=continuation;
            filter.Show(Totals(reasons),Totals(parts));
            scope=(filter.Part==null?reasons:parts).Where(t=>filter.Group==null || t.Item.Code==filter.Group).ToArray();
            availablePairs=pairs;
            page=(cursor,result);
            Paint(rows,result);
        } catch(Exception e) when(e is WarningException or JsonException or InvalidOperationException or IOException) {
            if(!overlay.IsShowing || refresh?.IsCancellationRequested==true)return;
            if(refresh!=null)ShowPending();
            var failure=e is WarningException ? e.Message : T(ClientKey.NoticeUnreadable);
            ShowMessage(result==null?failure:ClientText.Format(ClientKey.HomeDetailPair,result,failure));
            body.FindViewById(Resource.Id.notice_retry_read).Visibility=ViewStates.Visible;
        } finally {
            if(refresh!=null) {
                live=null;
                refresh.Dispose();
            }
        }
    }
    // The host pages one pair at a time. Keep the owner with each summary and cursor, even for identical paths.
    private async Task<(List<NoticeRows.Target> Rows,List<NoticeRows.Target> Reasons,List<NoticeRows.Target> Parts,(string Pair,string After)? Next)>
        Read(IEnumerable<PairInfo> owners,(string Pair,string After)? cursor,CancellationTokenSource refresh)
    {
        var token=refresh?.Token ?? default;
        var host=refresh==null?ui.Host:new ScreenHost(token);
        Task<List<ItemInfo>> All(ItemList input) => host.Rows<ItemInfo>(ScreenHost.Method(nameof(ItemList)),after=>input with { After=after });
        var reasons=new List<NoticeRows.Target>();
        var parts=new List<NoticeRows.Target>();
        var rows=new List<NoticeRows.Target>();
        (string Pair,string After)? continuation=null;
        var pending=cursor?.Pair;
        foreach(var owner in owners) {
            if(!overlay.IsShowing)break;
            var id=owner.Definition.Id;
            var summary=await All(NoticeFilter.Summary(id,hidden,search));
            token.ThrowIfCancellationRequested();
            // Pair errors have no item key, so the host's item-only reason index omits them.
            var error=!hidden && search==null && owner.Definition.LastError is {} code
                ? new ItemInfo(null,code,owner.ProblemText) : null;
            if(error!=null)reasons.Add(new(owner,error with {Count=1}));
            reasons.AddRange(summary.Select(item=>new NoticeRows.Target(owner,item)));
            if(filter.ReadsCharacters) {
                var characters=await All(NoticeFilter.CharacterSummary(id,hidden,search));
                token.ThrowIfCancellationRequested();
                parts.AddRange(NoticeFilter.WindowsParts(characters).Select(item=>new NoticeRows.Target(owner,item)));
            }
            if(pending!=null && pending!=id || continuation!=null)continue;
            pending=null;
            // Never accumulate a full host page for every pair. A cursor within a pair belongs to the host.
            if(rows.Count>=ScreenHost.PageSize) { continuation=(id,null); continue; }
            var after=cursor?.Pair==id?cursor?.After:null;
            if(error!=null && filter.Reason==error.Code && after==null)rows.Add(new(owner,error));
            var query=filter.Page(id,hidden,after,search);
            var page=ScreenHost.Value<Page<ItemInfo>>(await host.Call(ScreenHost.Method(nameof(ItemList)),query));
            token.ThrowIfCancellationRequested();
            rows.AddRange(page.Items.Select(item=>new NoticeRows.Target(owner,item)));
            if(page.Next!=null)continuation=(id,page.Next);
        }
        return (rows,reasons,parts,continuation);
    }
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
    private void Paint(List<NoticeRows.Target> rows,string result)
    {
        ShowMessage(string.Join(Environment.NewLine,new[]{result,rows.Count==0?T(ClientKey.EmptyNotices):null}.Where(s=>s!=null)));
        body.FindViewById<TextView>(Resource.Id.notice_scope).Text=string.Join(ui.GetString(Resource.String.row_separator),pair?.Definition.Name??T(ClientKey.ActivityAllPairs),T(hidden?ClientKey.IgnoredRows:ClientKey.NoticeShowCurrent));
        var funnel=body.FindViewById<ImageButton>(Resource.Id.notice_filter); funnel.Enabled=true;
        bool active=filter.Active || hidden || !string.IsNullOrEmpty(search) || Id!=null;
        funnel.SetImageResource(active?Resource.Drawable.ic_filter_active:Resource.Drawable.ic_filter);
        funnel.ContentDescription=active?ui.GetString(Resource.String.filters_active):T(ClientKey.ActivityFilters);
        var bulk=body.FindViewById(Resource.Id.notice_bulk);
        bulk.ContentDescription=string.Format(ui.GetString(Resource.String.bulk_actions),NoticeOffer.Count(filter.Scope));
        bulk.Visibility=actions.Offered(null).Length==0?ViewStates.Gone:ViewStates.Visible;
        body.FindViewById(Resource.Id.notice_next).Visibility=next==null?ViewStates.Gone:ViewStates.Visible;
        items.Update(list,rows);
    }
}
