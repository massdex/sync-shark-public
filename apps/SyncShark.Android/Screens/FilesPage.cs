using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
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
    private readonly ScreenActivity ui;
    private readonly Func<string,object,CancellationToken,Func<JsonElement,Task>,Task<ApiResult>> call;
    private readonly Func<string,object,CancellationToken,Func<JsonElement,Task>,Task<ApiResult>> request;
    private readonly FolderQuery accounts;
    private DropboxBrowser walker;
    private FilesActions actions;
    // The folder on screen, for the whole visit, in a list and in a search alike. Only opening it by its row gives its ID.
    private LiveItem opened = new("","");
    private Bundle saved; // what an earlier activity kept, until the page is built
    private string account, name;
    private ClientKey order = ClientKey.Name;
    private bool descending, visible;
    private bool pinned = true; // the head's saved choice; pinned until the user unpins it
    // The rows on screen, in order. A read collects its own by path, from its first page on, until it ends.
    private List<Target> rows = [];
    private Dictionary<string,Target> arrived;
    private (string Path,string Query,bool Deleted) place;
    private FilesRows table;
    private ListView list;
    private View root;
    private TextView line;
    private Button action;
    private AppBarLayout head;
    private ImageButton pin;
    private Action act;

    internal FilesPage(ScreenActivity ui,Bundle state,Func<string,object,CancellationToken,Func<JsonElement,Task>,Task<ApiResult>> request=null)
    {
        this.ui=ui; this.request=request; accounts=new(ui); call=request ?? ((method,input,token,page)=>new ScreenHost(token).Request(method,input,page));
        if(state==null) return;
        saved=state; account=state.GetString(nameof(account)); name=state.GetString(nameof(name));
        order=Enum.Parse<ClientKey>(state.GetString(nameof(order))); descending=state.GetBoolean(nameof(descending)); opened=new(state.GetString(nameof(place.Path)),state.GetString(nameof(opened)));
    }
    internal Bundle Store()
    {
        if(root==null) return saved;
        var state=new Bundle(); var at=walker?.Path ?? "";
        state.PutString(nameof(account),account); state.PutString(nameof(name),name); state.PutString(nameof(place.Path),at); state.PutString(nameof(place.Query),walker?.Query); state.PutBoolean(nameof(place.Deleted),walker?.Deleted==true);
        state.PutString(nameof(order),order.ToString()); state.PutBoolean(nameof(descending),descending); state.PutString(nameof(opened),Parent(at).Id); return state;
    }
    /// <summary>Ends the visit: its read is cancelled. The page itself stays for the next one.</summary>
    internal void Stop() { visible=false; walker?.Cancel(); accounts.Cancel(); FilesJobs.Ended-=Ended; foreach(var job in FilesJobs.All) job.Shown=null; }
    internal void Resume() { if(!visible) Open(); }
    /// <summary>Starts a visit: the page reads its place once.</summary>
    internal void Open()
    {
        Stop(); visible=true; FilesJobs.Ended+=Ended; // the actions outlive the page
        if(root==null) Build(); else Refresh();
        actions.Show(); actions.Jobs();
    }
    private void Ended(bool changed) { actions.Refill(); if(changed) Refresh(); }
    private void Build()
    {
        ui.StartPage(ClientText.Get(ClientKey.FilesTab),false);
        root=ui.LayoutInflater.Inflate(Resource.Layout.files_page,ui.Page,false); ui.Page.AddView(root);
        if(account!=null) walker=new(ui,account,call,Shown) { Page=Arrived,Top=(name,()=>Go(null,null)) };
        list=root.FindViewById<ListView>(Resource.Id.files_list);
        // However many actions are listed, they scroll with the list: the head keeps its size and the list its room.
        var jobs=root.FindViewById(Resource.Id.files_jobs); ((ViewGroup)jobs.Parent).RemoveView(jobs); list.AddFooterView(jobs,null,false);
        actions=new(ui,root,walker,name,Parent,request ?? FilesJobs.Request,()=>rows,()=>{ table.NotifyDataSetChanged(); Caption(); });
        list.Adapter=table=new(ui,Enter,actions);
        var menu=root.FindViewById(Resource.Id.files_menu); menu.Click+=(_,_)=>Menu(menu);
        line=root.FindViewById<TextView>(Resource.Id.folder_message);
        action=root.FindViewById<Button>(Resource.Id.files_action); action.Click+=(_,_)=>act();
        head=root.FindViewById<AppBarLayout>(Resource.Id.files_head); pin=root.FindViewById<ImageButton>(Resource.Id.files_pin); pin.Click+=(_,_)=>ui.Run(()=>Choose(SavePin)); Pin(); ui.Run(()=>Choose(ReadPin));
        FolderNavigation.Signs(root); var search=root.FindViewById(Resource.Id.folder_search);
        if(walker==null) {
            search.Visibility=root.FindViewById(Resource.Id.folder_new).Visibility=ViewStates.Gone;
            FolderNavigation.Crumbs(root,ClientText.Get(ClientKey.AllAccounts),"","",PathNames.Child,_=>{});
            Refresh(); return;
        }
        var box=root.FindViewById<TextInputLayout>(Resource.Id.folder_search_box);
        var field=FolderNavigation.DropboxSearch(ui,root,saved?.GetString(nameof(place.Query)),text=>walker.Search(text,walker.Deleted));
        search.ContentDescription=search.TooltipText=box.Hint=ClientText.Get(ClientKey.FilesSearch);
        box.SaveEnabled=field.SaveEnabled=false; // the page stores the search itself
        walker.Show(root,saved?.GetString(nameof(place.Path)),field.Text,saved?.GetBoolean(nameof(place.Deleted))==true);
    }
    // The pin cannot be pressed while its choice is read or saved.
    private async Task Choose(Func<Task<bool>> choice)
    {
        var button=pin; button.Enabled=false;
        try { pinned=await choice(); Pin(); }
        finally { button.Enabled=true; }
    }
    private async Task<bool> ReadPin()
    {
        var saved=await Appearance.Saved();
        // Older versions kept the choice here.
        const string key="Pin"; var old=ui.GetSharedPreferences(nameof(Appearance),FileCreationMode.Private);
        bool? before=old.Contains(key) ? old.GetBoolean(key,true) : null;
        return await Appearance.Take(saved?.PinFilesHeader,before,on=>new HostSettings(PinFilesHeader:on),_=>old.Edit().Remove(key).Commit()) ?? true;
    }
    private async Task<bool> SavePin() { bool on=!pinned; await Appearance.Send(new HostSettings(PinFilesHeader:on)); return on; }
    /// <summary>Shows the saved choice. Pinned, the head stands still; unpinned, it leaves with the list and comes back on the way up.</summary>
    private void Pin()
    {
        head.SetExpanded(true,false);
        var content=head.GetChildAt(0); var scroll=(AppBarLayout.LayoutParams)content.LayoutParameters;
        scroll.ScrollFlags=pinned ? AppBarLayout.LayoutParams.ScrollFlagNoScroll : AppBarLayout.LayoutParams.ScrollFlagScroll | AppBarLayout.LayoutParams.ScrollFlagEnterAlways;
        content.LayoutParameters=scroll;
        pin.Activated=pinned; pin.ContentDescription=pin.TooltipText=ui.GetString(pinned ? Resource.String.files_unpin : Resource.String.files_pin);
    }
    private void Refresh() { if(walker!=null) walker.Refresh(); else accounts.Start(ReadAccounts); }
    private void Go(string account,string name)
    {
        accounts.Cancel(); walker?.Stop(); walker=null; (this.account,this.name,saved,place)=(account,name,null,default); rows=[]; Build(); actions.Show(); actions.Jobs();
    }
    /// <summary>One step back: out of the selection, out of the search, up one folder, to all accounts. False when there is no step left.</summary>
    internal bool Back()
    {
        if(actions.Clear()) return true;
        if(walker==null) return false;
        if(walker.Query.Length!=0) walker.Navigate(walker.Path);
        else if(walker.Path.Length!=0) walker.Navigate(PathNames.Parent(walker.Path));
        else Go(null,null);
        return true;
    }

    private async Task ReadAccounts(CancellationToken token)
    {
        var progress=root.FindViewById(Resource.Id.folder_progress); progress.Visibility=ViewStates.Visible;
        Caption(); Say(ClientText.Format(ClientKey.FilesReading,ClientText.Get(ClientKey.AllAccounts)));
        try {
            var reply=await call(ScreenHost.Method(nameof(AccountList)),new AccountList(),token,null);
            if(token.IsCancellationRequested) return;
            if(!reply.IsOk()) throw InlineFolderLoad.Refused(reply);
            Publish(ScreenHost.Value<AccountInfo[]>(reply.Value).Select(a=>new Target(new(AccountName.Readable(a),true),"","",a)));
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
    private string Shown(IReadOnlyList<FolderChild> none,string path,string query,ApiResult reply)
    {
        root.FindViewById(Resource.Id.folder_progress).Visibility=reply==null ? ViewStates.Visible : ViewStates.Gone;
        if(reply==null) {
            arrived=null; Offer(null,null); Caption();
            if(place!=(path,query,walker.Deleted)) { place=(path,query,walker.Deleted); Publish([]); }
            opened=Parent(path); actions.Show();
            return query.Length!=0 ? ClientText.Get(ClientKey.FilesSearching) : ClientText.Format(ClientKey.FilesReading,path.Length==0 ? name : PathNames.Name(path));
        }
        // The account is no longer connected.
        if(reply.Status==ApiResult.Absent) { Go(null,null); return ""; }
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
        foreach(var item in FolderPicker.Listable(page)) {
            var folder=item.Folder ?? place.Path; var target=new Target(item,folder,PathNames.Child(folder,item.Name));
            arrived.TryAdd(target.Path,target);
        }
        if(first) Publish(arrived.Values);
        line.Text=ClientText.Format(ClientKey.FilesSoFar,arrived.Count);
    }
    // The walker puts a message that is safe to show into its own failed reply.
    private string Reason(ApiResult reply)=>ScreenHost.DisplayRefusal(reply) ?? reply.Value as string ?? ui.GetString(Resource.String.request_not_completed);
    private void Say(string text,ClientKey? label=null,Action act=null) { line.Text=text; Offer(label,act); }
    private void Offer(ClientKey? label,Action act)
    {
        this.act=act; action.Visibility=label==null ? ViewStates.Gone : ViewStates.Visible;
        if(label is {} key) action.Text=ClientText.Get(key);
    }

    /// <summary>Sorts rows in the order that every platform's Files list has.</summary>
    internal static void Sort(List<Target> rows,ClientKey order,bool descending,IComparer<string> names)
    {
        Func<FolderChild,long?> value=order switch { ClientKey.FilesSize=>item=>item.Size,ClientKey.FilesModified=>item=>item.Modified,_=>null };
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
        root.FindViewById<TextView>(Resource.Id.files_order).Text=ClientText.Format(descending ? ClientKey.FilesSortDown : ClientKey.FilesSortUp,ClientText.Get(order));
        var query=walker?.Query ?? ""; bool deleted=walker?.Deleted==true;
        var results=root.FindViewById<TextView>(Resource.Id.files_results); results.Text=ClientText.Format(ClientKey.FilesResults,query);
        results.Visibility=query.Length==0 ? ViewStates.Gone : ViewStates.Visible;
        bool active=order!=ClientKey.Name || descending || deleted || query.Length!=0;
        var menu=root.FindViewById<ImageButton>(Resource.Id.files_menu); menu.SetImageDrawable(actions.Any ? ActivityIcon.Sign(ui,GlyphPaths.More) : active ? ui.GetDrawable(Resource.Drawable.ic_filter_active) : ActivityIcon.Sign(ui,GlyphPaths.Filter));
        menu.ContentDescription=menu.TooltipText=actions.Any ? ClientText.Get(ClientKey.MoreActions) : active ? ui.GetString(Resource.String.filters_active) : ClientText.Get(ClientKey.ActivityFilters);
    }
    private void Menu(View anchor)
    {
        var popup=ChoiceMenu.Popup(anchor);
        var picked=actions.Menu(); var entries=picked ?? new (string Label,Action Act)[]{
            (ClientText.Get(ClientKey.FilesSortBy),()=>ChoiceMenu.Show(anchor,Orders.Select(o=>(o,ClientText.Get(o))).ToArray(),order,chosen=>Order(chosen,descending))),
            (ClientText.Get(ClientKey.FilesDirection),()=>ChoiceMenu.Show(anchor,[(false,ClientText.Get(ClientKey.FilesAscending)),(true,ClientText.Get(ClientKey.FilesDescending))],descending,chosen=>Order(order,chosen))),
            (ClientText.Get(ClientKey.Refresh),Refresh),
            (ClientText.Get(ClientKey.Clear),()=>{ Order(ClientKey.Name,false); walker?.Search(""); root.FindViewById<EditText>(Resource.Id.folder_query).Text=""; }),
            (ClientText.Get(ClientKey.FilesShowDeleted),()=>walker.Search(walker.Query,!walker.Deleted))};
        for(int i=0;i<entries.Length;i++) popup.Menu.Add(0,i,i,entries[i].Label);
        if(picked==null) popup.Menu.GetItem(entries.Length-1).SetCheckable(true).SetChecked(walker?.Deleted==true).SetEnabled(walker is { Query:"" });
        popup.MenuItemClick+=(_,e)=>{ e.Handled=true; entries[e.Item.ItemId].Act(); }; popup.Show();
    }

    private void Enter(Target target)
    {
        if(target.Account is {} chosen) Go(chosen.Id,target.Item.Name);
        else if(actions.Ticked(target)!=null) actions.Tick(target);
        else if(target.Item.IsFolder) { opened=new(target.Path,target.Item.Id ?? ""); walker.Navigate(target.Path); }
        else actions.Details(target);
    }
}
