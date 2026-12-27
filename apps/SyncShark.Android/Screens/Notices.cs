using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.BottomSheet;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Shows the current, host-filtered notice page and its admitted actions.</summary>
internal sealed class Notices(ScreenActivity ui)
{
    internal readonly NoticeFilter filter = new();
    internal PairInfo? pair;
    internal bool hidden, working;
    internal string? search;
    internal BottomSheetDialog overlay = null!;
    private View body = null!;
    // The pairs of the last read, which the filter offers while there is no status. They lose their counts when a status was not read.
    private IReadOnlyList<PairInfo>? availablePairs;
    private (string Pair,string? After)? next;
    private ((string Pair,string? After)? cursor,string? result) page;
    // The newest read while it runs, with the pairs it was asked for.
    private (CancellationTokenSource Source,IReadOnlyList<PairInfo>? Pairs)? reading;
    internal CancellationTokenSource? live=>reading?.Source;
    internal NoticeRows.Target[] scope=[];
    private NoticeActions actions = null!;
    private NoticeRows items = null!;
    private ListView list = null!;
    internal bool RowsReady=>body.FindViewById(Resource.Id.notice_filter)!.Enabled;
    internal string? Id => pair?.Definition.Id;
    /// <summary>A view of the open sheet, over which a message can stand.</summary>
    internal View Sheet => body;
    internal static string T(ClientKey key) => ClientText.Get(key);
    internal async Task Show()
    {
        LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,nameof(ClientKey.Notices));
        body=ui.LayoutInflater.Inflate(Resource.Layout.notices_sheet,null)!;
        overlay=new BottomSheetDialog(ui); DetailSheet.SetContent(overlay,body);
        var sheet=(View)body.Parent!;
        var layout=sheet.LayoutParameters!; layout.Height=ViewGroup.LayoutParams.MatchParent; sheet.LayoutParameters=layout;
        actions=new NoticeActions(ui,this);
        list=body.FindViewById<ListView>(Resource.Id.notice_items)!;
        list.Adapter=items=new NoticeRows(ui,this,actions);
        body.FindViewById(Resource.Id.notice_filter)!.Click+=(_,_)=>{if(!working && (ui.Snapshot.Items ?? availablePairs) is {} pairs)new NoticeFilters(ui,this,pairs).Show();};
        var bulk=body.FindViewById(Resource.Id.notice_bulk)!;
        bulk.Click+=(_,_)=>{if(!working)actions.Menu(bulk,null);};
        body.FindViewById<Button>(Resource.Id.notice_next)!.Text=T(ClientKey.NoticeNextPage);
        body.FindViewById(Resource.Id.notice_next)!.Click+=(_,_)=>{if(working || next==null)return; LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,nameof(ClientKey.NoticeNextPage)); ui.Run(()=>Load(next));};
        body.FindViewById<TextView>(Resource.Id.notice_title)!.Text=T(ClientKey.Notices);
        body.FindViewById<Button>(Resource.Id.notice_retry_read)!.Text=T(ClientKey.Refresh);
        body.FindViewById(Resource.Id.notice_retry_read)!.Click+=(_,_)=>{if(working)return; LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,nameof(ClientKey.Refresh)); ui.Run(()=>Load());};
        var close=body.FindViewById<ImageButton>(Resource.Id.notice_close)!;
        close.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Close));
        close.Click+=(_,_)=>overlay.Dismiss();
        overlay.Show();
        ui.CurrentNotices=this;
        await Load();
    }
    internal void ClearFilters()
    {
        pair=null; hidden=false; search=null; filter.Clear();
        ui.Run(()=>Load());
    }
    private bool InScope(PairInfo owner) => Id==null || owner.Definition.Id==Id;
    internal void PairsChanged(ScreenHost? host=null)
    {
        if(!overlay.IsShowing)return;
        IEnumerable<(string,string?,long?)> Status(IReadOnlyList<PairInfo> pairs) =>
            pairs.Where(InScope).Select(p=>(p.Definition.Id,p.Definition.LastError,p.Notices));
        // Compare with the requested status: a change back to the displayed count also supersedes it. A read by hand counts too, and one that failed was asked for its status.
        var previous=reading is {} current && !current.Source.IsCancellationRequested ? current.Pairs : availablePairs;
        if(previous!=null && Status(previous).SequenceEqual(Status(ui.Pairs)))return;
        // Nothing is read for an action. The next status is read, also when it is the same again as the one that the rows were read for: a status always has counts.
        if(working){ if(ui.Snapshot.Items!=null && availablePairs is {} kept && kept.Any(p=>p.Notices!=null))availablePairs=kept.Select(p=>p with {Notices=null}).ToArray(); return; }
        var source=CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        ui.Run(()=>Load(page.cursor,page.result,refresh:source,host:host ?? new ScreenHost(source.Token)),source.Token);
    }
    // One function: one source marks this read from its first request to its last line, and only while it is the newest may it show its rows or its failure.
    internal async Task Load((string Pair,string? After)? cursor=null,string? result=null,PairInfo? changed=null,CancellationTokenSource? refresh=null,ScreenHost? host=null)
    {
        if(!overlay.IsShowing)return;
        live?.Cancel();
        if(refresh==null)ShowPending();
        // A request that runs ends with the page; the source says that a newer read has taken this one's place, which then sends no further request.
        var newest=refresh ?? new CancellationTokenSource();
        var pairs=ui.Snapshot.Items;
        reading=(newest,pairs);
        page=(cursor,result); // A newer read goes on from the page and the result this one was asked for.
        try {
            pairs??=await ui.Host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),after=>{ newest.Token.ThrowIfCancellationRequested(); return new PageFrom(after); });
            // A closed sheet reads no further pair.
            var owners=pairs.Where(InScope).Select(p=>p.Definition.Id==changed?.Definition.Id?changed:p).TakeWhile(_=>overlay.IsShowing);
            var source=host ?? ui.Host;
            var read=await NoticePages.Read((query,replaced)=>{ replaced.ThrowIfCancellationRequested(); return source.Request(ScreenHost.Method(nameof(ItemList)),query); },
                owners,filter.Page(string.Empty,hidden,null,search),hidden,filter.ReadsCharacters,cursor,ScreenHost.PageSize,newest.Token);
            if(!overlay.IsShowing || newest.IsCancellationRequested)return;
            var refused=read.Failed is {} reply?InlineFolderLoad.Refused(reply):null;
            if(refused!=null && read.Rows.Count==0)throw refused; // Nothing newer to show in place of the rows.
            next=read.Next;
            var reasons=Targets(read.Reasons); var parts=Targets(read.Parts);
            filter.Show(Totals(reasons),Totals(parts));
            // The pair's own notice counts in the filter, but has no actions. While a pair cannot be read, the filtered set is not known and has none either.
            scope=refused!=null?[]:filter.Chosen(reasons,parts,t=>t.Item).Where(t=>t.Item.Actions!=null).ToArray();
            availablePairs=pairs;
            Paint(Targets(read.Rows),result);
            if(refused!=null) {
                LogFiles.Report(nameof(Notices),refused);
                ShowFailure(result,refused.Message);
            }
        } catch(System.OperationCanceledException) when(newest.IsCancellationRequested) { // The newer read shows the rows.
        } catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            if(!overlay.IsShowing || newest.IsCancellationRequested)return;
            availablePairs=pairs;
            if(refresh!=null)ShowPending();
            ShowFailure(result,LogFiles.Report(nameof(Notices),e));
        } finally {
            if(live==newest)reading=default;
            newest.Dispose();
        }
    }
    private static NoticeRows.Target[] Targets(IEnumerable<(PairInfo Owner,ItemInfo Item)> found) =>
        found.Select(t=>new NoticeRows.Target(t.Owner,t.Item)).ToArray();
    private static ItemInfo[] Totals(IEnumerable<NoticeRows.Target> entries) =>
        entries.GroupBy(t=>t.Item.Code,t=>t.Item).Select(group=>group.First() with {Count=NoticeOffer.Count(group)}).ToArray();
    private void ShowPending()
    {
        ShowMessage(T(ClientKey.LoadingRows));
        body.FindViewById(Resource.Id.notice_progress)!.Visibility=ViewStates.Visible;
        body.FindViewById(Resource.Id.notice_filter)!.Enabled=false;
        body.FindViewById(Resource.Id.notice_bulk)!.Visibility=ViewStates.Gone;
        body.FindViewById(Resource.Id.notice_next)!.Visibility=ViewStates.Gone;
        body.FindViewById(Resource.Id.notice_retry_read)!.Visibility=ViewStates.Gone;
    }
    internal void ShowMessage(string? text)
    {
        body.FindViewById(Resource.Id.notice_progress)!.Visibility=ViewStates.Gone;
        body.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text=text;
    }
    private void ShowFailure(string? result,string failure)
    {
        // Instead of the general sentence the sheet names what it could not read, as Windows does.
        if(failure==InlineFolderLoad.General)failure=T(ClientKey.NoticeUnreadable);
        ShowMessage(result==null?failure:ClientText.Format(ClientKey.HomeDetailPair,result,failure));
        body.FindViewById(Resource.Id.notice_retry_read)!.Visibility=ViewStates.Visible;
    }
    private void Paint(NoticeRows.Target[] rows,string? result)
    {
        ShowMessage(result);
        body.FindViewById(Resource.Id.notice_retry_read)!.Visibility=ViewStates.Gone;
        ShowNothing(rows.Length==0);
        long count=NoticeOffer.Count(filter.Scope);
        body.FindViewById<TextView>(Resource.Id.notice_scope)!.Text=string.Join(ui.GetString(Resource.String.row_separator),
            hidden?T(ClientKey.IgnoredRows):count==1?T(ClientKey.OneCurrentNotice):ClientText.Format(ClientKey.NoticeOpenForPair,count),pair?.Definition.Name??T(ClientKey.AllPairs));
        var funnel=body.FindViewById<ImageButton>(Resource.Id.notice_filter)!; funnel.Enabled=true;
        bool active=filter.Active || hidden || !string.IsNullOrEmpty(search) || Id!=null;
        funnel.SetImageResource(active?Resource.Drawable.ic_filter_active:Resource.Drawable.ic_filter);
        funnel.ContentDescription=active?ui.GetString(Resource.String.filters_active):T(ClientKey.ActivityFilters);
        var bulk=body.FindViewById(Resource.Id.notice_bulk)!;
        bulk.ContentDescription=string.Format(ui.GetString(Resource.String.bulk_actions),NoticeOffer.Count(scope.Select(t=>t.Item)));
        bulk.Visibility=actions.Offered(null).Length==0?ViewStates.Gone:ViewStates.Visible;
        body.FindViewById(Resource.Id.notice_next)!.Visibility=next==null?ViewStates.Gone:ViewStates.Visible;
        items.Update(list,rows);
    }
    // A pair chosen by the page behind the sheet is no filter that hides notices of that pair.
    private void ShowNothing(bool empty)
    {
        var place=body.FindViewById<FrameLayout>(Resource.Id.notice_empty)!;
        place.RemoveAllViews();
        list.Visibility=empty ? ViewStates.Gone : ViewStates.Visible;
        place.Visibility=empty ? ViewStates.Visible : ViewStates.Gone;
        if(!empty) return;
        bool filtered=filter.Active || hidden || !string.IsNullOrEmpty(search);
        EmptyState.Show(place,T(filtered ? ClientKey.NoticesNoMatch : ClientKey.EmptyNotices),action:filtered ? T(ClientKey.ClearFilters) : null,act:ClearFilters);
    }
}
