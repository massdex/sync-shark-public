using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.OS;
using Android.Views;
using Android.Widget;
using Google.Android.Material.AppBar;
using Google.Android.Material.TextField;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;
using Target = SyncShark.Android.Screens.FilesRows.Target;

namespace SyncShark.Android.Screens;

/// <summary>The Files page: all accounts, or one account walked by <see cref="DropboxBrowser"/>. It keeps the rows of the place on screen, their order and the texts; <see cref="FilesActions"/> acts on them.</summary>
internal sealed class FilesPage
{
    private static readonly ClientKey[] Orders = [ClientKey.Name,ClientKey.FilesModified,ClientKey.FilesSize];
    private const string FilesRow = nameof(FilesRow); // the word that Windows logs for a folder opened by its row
    private readonly ScreenActivity ui;
    private readonly Func<string,object,CancellationToken,Func<JsonElement,Task>?,Task<ApiResult>> call;
    private readonly Func<string,object,CancellationToken,Func<JsonElement,Task>?,Task<ApiResult>>? request;
    private readonly FolderQuery accounts;
    private DropboxBrowser? walker; // null while all accounts are shown
    // Build makes the page and sets the fields that start as null!; Open runs it before anything else of the page.
    private FilesActions actions=null!;
    // The folder on screen, for the whole visit, in a list and in a search alike. Only opening it by its row gives its ID.
    private LiveItem opened = new("","");
    private Bundle? saved; // what an earlier activity kept, until the page is built
    private string? account; // null for all accounts
    private string name="";
    private ClientKey order = ClientKey.Name;
    private bool descending, visible;
    private bool? pinned; // the head's saved choice; null until it is read, and shown as pinned
    // The rows on screen, in order. A read collects its own by path, from its first page on, until it ends.
    private List<Target> rows = [];
    private Dictionary<string,Target>? arrived;
    private (string Path,string Query,bool Deleted) place; // Deleted holds also in all accounts and in the account that is opened next
    // The places visited, as on every platform: an account or all of them, and a folder. A search is no place of its own. They live as long as the app's process, and a page that starts anew forgets them.
    private static List<(string? Account,string Name,string Path)> places=[(null,"","")];
    private static int standing; // which of them is on screen
    private FilesRows table=null!;
    private ListView list=null!;
    private View? root; // null until Build
    private TextView line=null!;
    private Button action=null!;
    // Why the small pictures are missing; it stands beside the message of the folder, so that neither hides the other or its Retry.
    private TextView pictures=null!;
    private Button again=null!;
    private AppBarLayout head=null!;
    private ImageButton pin=null!;
    private Action? act, repeat;

    internal FilesPage(ScreenActivity ui,Bundle? state,Func<string,object,CancellationToken,Func<JsonElement,Task>?,Task<ApiResult>>? request=null)
    {
        this.ui=ui; this.request=request; accounts=new(ui); call=request ?? ((method,input,token,page)=>new ScreenHost(token).Request(method,input,page));
        if(state==null) { Forget(); return; }
        saved=state; account=state.GetString(nameof(account)); name=state.GetString(nameof(name)) ?? "";
        order=Enum.Parse<ClientKey>(state.GetString(nameof(order))!); descending=state.GetBoolean(nameof(descending)); opened=new(state.GetString(nameof(place.Path)) ?? "",state.GetString(nameof(opened)) ?? ""); place.Deleted=state.GetBoolean(nameof(place.Deleted));
    }
    private static void Forget() { places=[(null,"","")]; standing=0; }
    internal Bundle? Store()
    {
        if(root==null) return saved;
        var state=new Bundle(); var at=walker?.Path ?? "";
        state.PutString(nameof(account),account); state.PutString(nameof(name),name); state.PutString(nameof(place.Path),at); state.PutString(nameof(place.Query),walker?.Query); state.PutBoolean(nameof(place.Deleted),place.Deleted);
        state.PutString(nameof(order),order.ToString()); state.PutBoolean(nameof(descending),descending); state.PutString(nameof(opened),Parent(at).Id); return state;
    }
    /// <summary>Ends the visit: its read is cancelled. The page itself stays for the next one. A read that a late answer starts meanwhile only lists.</summary>
    internal void Stop() { visible=false; walker?.Changed=null; walker?.Cancel(); accounts.Cancel(); table?.Pictures?.Cancel(visible); FilesJobs.Ended-=Ended; foreach(var job in FilesJobs.All) job.Shown=null; }
    internal void Resume() { if(!visible) Open(); }
    /// <summary>Starts a visit: the page reads its place once.</summary>
    internal void Open()
    {
        Stop(); visible=true; FilesJobs.Ended+=Ended; // the actions outlive the page
        if(root==null) Build(saved?.GetString(nameof(place.Path)) ?? "");
        else {
            if(table.Pictures!=null) { table.Pictures.Cancel(visible); list.InvalidateViews(); } // The rows whose pictures Stop broke off ask again.
            walker?.Changed=Changed; Refresh();
        }
        actions.Show(); actions.Jobs();
        if(pinned==null && pin.Enabled) ui.Run(()=>Choose(null));
    }
    private void Ended(bool changed) { actions.Refill(); if(changed) Refresh(); }
    /// <summary>The user has answered a window or page for files or a folder of the phone, which stood over this page.</summary>
    internal void Answered() { if(visible) { actions.Show(); actions.Jobs(); } } // Otherwise the next visit shows the action.
    private void Build(string start)
    {
        ui.StartPage(ClientText.Get(ClientKey.FilesTab),false);
        root=ui.LayoutInflater.Inflate(Resource.Layout.files_page,ui.Page,false)!; ui.Page.AddView(root);
        if(account!=null) walker=new(ui,account,call,Shown) { Page=Arrived,Changed=Changed,Top=(name,()=>{ Pressed(nameof(ClientKey.Account)); Go(null,""); },path=>{ Pressed(nameof(Go)); walker!.Navigate(path); }) };
        list=root.FindViewById<ListView>(Resource.Id.files_list)!;
        // However many actions are listed, they scroll with the list: the head keeps its size and the list its room.
        var jobs=root.FindViewById(Resource.Id.files_jobs)!; ((ViewGroup)jobs.Parent!).RemoveView(jobs); list.AddFooterView(jobs,null,false);
        actions=new(ui,root,walker,name,Parent,request ?? FilesJobs.Request,()=>rows,()=>{ table.NotifyDataSetChanged(); Caption(); });
        list.Adapter=table=new(ui,Enter,actions);
        pictures=root.FindViewById<TextView>(Resource.Id.files_pictures)!;
        again=root.FindViewById<Button>(Resource.Id.files_pictures_retry)!; again.Text=ClientText.Get(ClientKey.Retry); again.Click+=(_,_)=>repeat?.Invoke();
        if(walker!=null) table.Pictures=new(ui,list,account!,call,Unpictured);
        var menu=root.FindViewById(Resource.Id.files_menu)!; menu.Click+=(_,_)=>Menu(menu);
        line=root.FindViewById<TextView>(Resource.Id.folder_message)!;
        action=root.FindViewById<Button>(Resource.Id.files_action)!; action.Click+=(_,_)=>act?.Invoke();
        head=root.FindViewById<AppBarLayout>(Resource.Id.files_head)!; var earlier=pin; pin=root.FindViewById<ImageButton>(Resource.Id.files_pin)!; pin.Enabled=earlier?.Enabled!=false; pin.Click+=(_,_)=>ui.Run(()=>Choose(pinned==false)); Pin();
        FolderNavigation.Signs(root); var search=root.FindViewById(Resource.Id.folder_search)!;
        if(walker==null) {
            search.Visibility=root.FindViewById(Resource.Id.folder_new)!.Visibility=ViewStates.Gone;
            FolderNavigation.Crumbs(root,ClientText.Get(ClientKey.AllAccounts),"","",PathNames.Child,_=>{});
            Refresh(); return;
        }
        var box=root.FindViewById<TextInputLayout>(Resource.Id.folder_search_box)!;
        var field=FolderNavigation.DropboxSearch(ui,root,saved?.GetString(nameof(place.Query)),text=>walker.Search(text,walker.Deleted));
        search.ContentDescription=search.TooltipText=box.Hint=ClientText.Get(ClientKey.FilesSearch);
        box.SaveEnabled=field.SaveEnabled=false; // the page stores the search itself
        walker.Show(root,start,field.Text,place.Deleted);
    }
    // Saves the choice, or reads the saved one when there is none. Meanwhile the pin cannot be pressed, also when another account is opened. A page reads it until it knows it, once in a visit.
    private async Task Choose(bool? on)
    {
        pin.Enabled=false;
        try {
            if(on!=null) await Appearance.Save(new HostSettings(PinFilesHeader:on));
            pinned=on ?? await Appearance.Pinned(); Pin();
        } finally { pin.Enabled=true; }
    }
    /// <summary>Shows the saved choice. Pinned, the head stands still; unpinned, it leaves with the list and comes back on the way up.</summary>
    private void Pin()
    {
        head.SetExpanded(true,false);
        var content=head.GetChildAt(0)!; var scroll=(AppBarLayout.LayoutParams)content.LayoutParameters!;
        bool still=pinned!=false; scroll.ScrollFlags=still ? AppBarLayout.LayoutParams.ScrollFlagNoScroll : AppBarLayout.LayoutParams.ScrollFlagScroll | AppBarLayout.LayoutParams.ScrollFlagEnterAlways;
        content.LayoutParameters=scroll;
        pin.Activated=still; pin.ContentDescription=pin.TooltipText=ui.GetString(still ? Resource.String.files_unpin : Resource.String.files_pin);
    }
    private void Refresh() { if(walker!=null) walker.Refresh(); else accounts.Start(ReadAccounts); }
    private void Go(string? account,string name,string path="")
    {
        accounts.Cancel(); walker?.Stop(); table.Pictures?.Cancel(false); walker=null; (this.account,this.name,saved,place,opened)=(account,name,null,("","",place.Deleted),new LiveItem("","")); rows=[]; Visit(path); Build(path); actions.Show(); actions.Jobs();
        if(ui is Main main) PhoneChoice.AskAgain(main); // The page for a folder of the phone can have stood where this one is now.
    }
    /// <summary>One step back: out of the selection, out of the search, to the place visited before. False at the first place.</summary>
    internal bool Back()
    {
        if(actions.Clear()) return true;
        if(walker is { Query.Length:>0 }) { walker.Navigate(walker.Path); return true; }
        if(standing==0) return false;
        Step(-1,ClientKey.FilesBack); return true;
    }
    // Another place than the one on screen drops the places that lay ahead.
    private void Visit(string path)
    {
        if((account,path)==(places[standing].Account,places[standing].Path)) return;
        places.RemoveRange(standing+1,places.Count-standing-1); places.Add((account,name,path)); standing++;
    }
    private void Step(int by,ClientKey label)
    {
        Pressed(label.ToString());
        standing+=by; var to=places[standing];
        if(walker!=null && to.Account==account) walker.Navigate(to.Path); else Go(to.Account,to.Name,to.Path);
    }

    private async Task ReadAccounts(CancellationToken token)
    {
        var progress=root!.FindViewById(Resource.Id.folder_progress)!; progress.Visibility=ViewStates.Visible;
        Caption(); Say(ClientText.Format(ClientKey.FilesReading,ClientText.Get(ClientKey.AllAccounts)));
        try {
            var reply=await call(ScreenHost.Method(nameof(AccountList)),new AccountList(),token,null);
            if(token.IsCancellationRequested) return;
            if(!reply.IsOk()) throw InlineFolderLoad.Refused(reply);
            var listed=ScreenHost.Value<AccountInfo[]>(reply.Value); var names=listed.ToDictionary(a=>a.Id,AccountName.Readable);
            Publish(listed.Select(a=>new Target(new(AccountName.Choice(names,a.Id),true),"","",a)));
            if(rows.Count!=0) Say(""); else Say(ui.GetString(Resource.String.no_accounts),ClientKey.FilesConnect,()=>ui.Navigation.SelectedItemId=Resource.Id.tab_settings);
        } catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            var said=LogFiles.Report(nameof(AccountList),e);
            if(!token.IsCancellationRequested) Say(said,ClientKey.Retry,Refresh);
        }
        finally { if(!token.IsCancellationRequested) progress.Visibility=ViewStates.Gone; }
    }

    /// <summary>The folder that a path means: the one on screen as it was opened; any other is only a path until <see cref="FilesJobs"/> finds its ID.</summary>
    private LiveItem Parent(string folder)=>PathNames.Same(folder,opened.Path) ? opened : new(folder,"");
    // The walker calls this at the start of a read (no reply) and at its end; the rows came through Arrived.
    private string Shown(IReadOnlyList<FolderChild> none,string path,string query,ApiResult? reply)
    {
        root!.FindViewById(Resource.Id.folder_progress)!.Visibility=reply==null ? ViewStates.Visible : ViewStates.Gone;
        if(reply==null) {
            arrived=null; Offer(null,null);
            var at=(path,query,walker!.Deleted); Visit(path);
            if(place!=at) { place=at; table.Pictures?.Cancel(visible); Publish([]); }
            Caption();
            opened=Parent(path); actions.Show();
            return query.Length!=0 ? ClientText.Get(ClientKey.FilesSearching) : ClientText.Format(ClientKey.FilesReading,path.Length==0 ? name : PathNames.Name(path));
        }
        // The account is no longer connected, so no place in it is kept: Back would only end here again.
        if(reply.Status==ApiResult.Absent) { Forget(); Go(null,""); return ""; }
        if(arrived!=null ? arrived.Count!=rows.Count : reply.IsOk() && rows.Count!=0) Publish(arrived?.Values ?? Enumerable.Empty<Target>());
        arrived=null;
        if(reply.IsOk()) return rows.Count!=0 ? "" : query.Length==0 ? ClientText.Get(ClientKey.FilesEmpty) : ClientText.Format(ClientKey.FilesNoResults,query);
        Offer(ClientKey.Retry,Refresh);
        return ClientText.Format(reply.Status!=ApiResult.Partial ? ClientKey.FilesFailure : query.Length==0 ? ClientKey.FilesPartial : ClientKey.FilesPartialSearch,Reason(reply));
    }
    // The first page replaces the rows at once; the others only count until the read ends.
    private void Arrived(FolderChild[] page)
    {
        bool first=arrived==null; arrived??=new(PathNames.Comparer);
        foreach(var target in Targets(page)) arrived.TryAdd(target.Path,target);
        if(first) Publish(arrived.Values);
        line.Text=ClientText.Format(ClientKey.FilesSoFar,arrived.Count);
    }
    private IEnumerable<Target> Targets(FolderChild[] page)
    {
        foreach(var item in FolderPicker.Listable(page)) { var folder=item.Folder ?? place.Path; yield return new(item,folder,PathNames.Child(folder,item.Name)); }
    }
    // Something changed in the folder while it is open. Ticks and the place in the list stay.
    private void Changed(FolderChild[] items)
    {
        bool empty=rows.Count==0; var now=rows.ToDictionary(row=>row.Path,PathNames.Comparer);
        foreach(var target in Targets(items)) { now.Remove(target.Path); if(target.Item.Deleted!=true || place.Deleted) now.Add(target.Path,target); }
        Publish(now.Values); if(empty!=(rows.Count==0)) line.Text=empty ? "" : ClientText.Get(ClientKey.FilesEmpty);
    }
    // The walker puts a message that is safe to show into its own failed reply.
    private string Reason(ApiResult reply)=>ScreenHost.DisplayRefusal(reply) ?? reply.Value as string ?? ui.GetString(Resource.String.request_not_completed);
    private void Say(string text,ClientKey? label=null,Action? act=null) { line.Text=text; Offer(label,act); }
    private void Offer(ClientKey? label,Action? act)
    {
        this.act=act; action.Visibility=label==null ? ViewStates.Gone : ViewStates.Visible;
        if(label is {} key) action.Text=ClientText.Get(key);
    }
    // Null when the pictures are no longer missing.
    private void Unpictured((string Reason,Action Retry)? failure)
    {
        pictures.Text=failure?.Reason; repeat=failure?.Retry;
        pictures.Visibility=again.Visibility=failure==null ? ViewStates.Gone : ViewStates.Visible;
    }

    /// <summary>Sorts rows in the order that every platform's Files list has.</summary>
    internal static void Sort(List<Target> rows,ClientKey order,bool descending,IComparer<string> names)
    {
        Func<FolderChild,long?>? value=order switch { ClientKey.FilesSize=>item=>item.Size,ClientKey.FilesModified=>item=>item.Modified,_=>null };
        rows.Sort((a,b)=>FolderPicker.CompareRows((a.Item,a.Account?.Id,a.Path),(b.Item,b.Account?.Id,b.Path),value,descending,names));
    }
    // A list at its top stays at the top; otherwise the first visible row keeps its place.
    private void Publish(IEnumerable<Target> shown,bool top=false)
    {
        top|=list.FirstVisiblePosition==0 && (list.GetChildAt(0)?.Top ?? 0)>=0;
        rows=[..shown]; Sort(rows,order,descending,StringComparer.CurrentCultureIgnoreCase); table.Update(list,rows); actions.Keep();
        if(top) list.SetSelection(0);
        if(rows.Count==0) head.SetExpanded(true); // an empty list cannot bring the head and its message back
    }
    private void Order(ClientKey order,bool descending)
    {
        if(this.order==order && this.descending==descending) return;
        this.order=order; this.descending=descending; Caption(); Publish(rows,true);
    }
    private void Caption()
    {
        var page=root!; page.FindViewById<TextView>(Resource.Id.files_order)!.Text=ClientText.Format(descending ? ClientKey.FilesSortDown : ClientKey.FilesSortUp,ClientText.Get(order));
        var query=walker?.Query ?? "";
        var results=page.FindViewById<TextView>(Resource.Id.files_results)!; results.Text=ClientText.Format(ClientKey.FilesResults,query);
        results.Visibility=query.Length==0 ? ViewStates.Gone : ViewStates.Visible;
        bool active=order!=ClientKey.Name || descending || place.Deleted || query.Length!=0;
        var menu=page.FindViewById<ImageButton>(Resource.Id.files_menu)!; menu.SetImageDrawable(actions.Any ? ActivityIcon.Sign(ui,GlyphPaths.More) : active ? ui.GetDrawable(Resource.Drawable.ic_filter_active) : ActivityIcon.Sign(ui,GlyphPaths.Filter));
        menu.ContentDescription=menu.TooltipText=actions.Any ? ClientText.Get(ClientKey.MoreActions) : active ? ui.GetString(Resource.String.filters_active) : ClientText.Get(ClientKey.ActivityFilters);
    }
    private void Menu(View anchor)
    {
        var popup=ChoiceMenu.Popup(anchor); var menu=popup.Menu!;
        var picked=actions.Menu(); (string Label,Action Act)[] entries=picked ?? [..Possible(),
            (ClientText.Get(ClientKey.FilesSortBy),()=>ChoiceMenu.Show(anchor,Orders.Select(o=>(o,ClientText.Get(o))).ToArray(),order,chosen=>Order(chosen,descending))),
            (ClientText.Get(ClientKey.FilesDirection),()=>ChoiceMenu.Show(anchor,[(false,ClientText.Get(ClientKey.FilesAscending)),(true,ClientText.Get(ClientKey.FilesDescending))],descending,chosen=>Order(order,chosen))),
            (ClientText.Get(ClientKey.Refresh),Refresh),
            (ClientText.Get(ClientKey.Clear),()=>{ if(place.Deleted) LogDeleted(false); Order(ClientKey.Name,false); if(walker!=null) walker.Search(""); else { place.Deleted=false; Caption(); } root!.FindViewById<EditText>(Resource.Id.folder_query)!.Text=""; }),
            (ClientText.Get(ClientKey.FilesShowDeleted),()=>{ LogDeleted(!place.Deleted); walker?.Search(walker.Query,!walker.Deleted); })];
        for(int i=0;i<entries.Length;i++) menu.Add(0,i,i,entries[i].Label);
        if(picked==null) menu.GetItem(entries.Length-1)!.SetCheckable(true).SetChecked(place.Deleted).SetEnabled(walker is { Query:"" });
        popup.MenuItemClick+=(_,e)=>{ e.Handled=true; entries[e.Item!.ItemId].Act(); }; popup.Show();
    }
    // As on Windows, the log keeps what was pressed, never the place, which would name the user's folders. What the page does by itself is no press.
    private static void Pressed(string action,string detail="")=>LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,action,detail);
    private static void LogDeleted(bool on)=>Pressed(nameof(ClientKey.FilesShowDeleted),on.ToString());
    // The entries of the menu that are there only at times: the way forward, and uploads into the folder on screen.
    private IEnumerable<(string Label,Action Act)> Possible()
    {
        if(standing+1<places.Count) {
            var (id,label,path)=places[standing+1];
            yield return (ClientText.Format(ClientKey.FilesForwardTo,path.Length!=0 ? PathNames.Name(path) : id!=null ? label : ClientText.Get(ClientKey.AllAccounts)),()=>Step(1,ClientKey.FilesForward));
        }
        if(walker is not { Query:"" }) yield break;
        yield return (ClientText.Get(ClientKey.FilesUpload),actions.UploadFiles);
        yield return (ClientText.Get(ClientKey.FilesUploadFolder),actions.UploadFolder);
    }

    private void Enter(Target target)
    {
        if(target.Account is {} chosen) { Pressed(nameof(ClientKey.Account)); Go(chosen.Id,target.Item.Name); }
        else if(actions.Ticked(target)!=null) actions.Tick(target);
        else if(target.Item.IsFolder) { Pressed(FilesRow); opened=new(target.Path,target.Item.Id ?? ""); walker?.Navigate(target.Path); }
        else actions.Details(target);
    }
}
