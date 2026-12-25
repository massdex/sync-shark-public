using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;
using Call = System.Func<string,object,System.Threading.CancellationToken,System.Func<System.Text.Json.JsonElement,System.Threading.Tasks.Task>?,System.Threading.Tasks.Task<SyncShark.Cli.Shared.Api.ApiResult>>;
using Target = SyncShark.Android.Screens.FilesRows.Target;

namespace SyncShark.Android.Screens;

/// <summary>What can be done with the items of one account: the ticked rows, the offers for them, and the questions and sheets. <see cref="FilesJobs"/> does the work.</summary>
internal sealed class FilesActions(ScreenActivity ui,View root,DropboxBrowser? walker,string name,Func<string,LiveItem> parent,Call call,Func<IEnumerable<Target>> rows,Action redraw)
{
    private readonly Dictionary<string,Target> ticked=new(PathNames.Comparer);
    private Action? refill; // shows the result and the buttons of now in the open sheet of an action

    internal bool Any=>ticked.Count!=0;
    /// <summary>Whether a row is ticked; null while no row is.</summary>
    internal bool? Ticked(Target row)=>!Any ? null : ticked.ContainsKey(row.Path);
    // Until the next layout a pressed row can show an item that was replaced or has left, so a new tick takes the item as the list on screen has it.
    internal void Tick(Target row) { if(!ticked.Remove(row.Path) && rows().FirstOrDefault(r=>PathNames.Same(r.Path,row.Path) && Same(r,row)) is {} now) ticked.Add(now.Path,now); Drawn(); }
    internal bool Clear() { bool any=Any; ticked.Clear(); if(any) Drawn(); return any; }
    /// <summary>Keeps the ticks of the items that are still the same in the list on screen, as that list has them.</summary>
    internal void Keep()
    {
        if(!Any) return;
        var same=rows().Where(r=>ticked.TryGetValue(r.Path,out var old) && Same(r,old)).ToArray();
        ticked.Clear(); foreach(var row in same) ticked.Add(row.Path,row); Drawn();
    }
    // Of two rows with the same path: whether they are the same item.
    private static bool Same(Target a,Target b)=>a.Item.Id==b.Item.Id && a.Item.Deleted==b.Item.Deleted;
    private void Drawn() { redraw(); Show(); }

    /// <summary>Shows the number of ticks, the waiting items and their buttons.</summary>
    internal void Show()
    {
        // The page for a folder of the phone can stand over this one, with a title of its own.
        if(root.Parent==ui.Page) ui.Title=Any ? ClientText.Format(ClientKey.FilesSelected,ticked.Count) : ClientText.Get(ClientKey.FilesTab);
        var line=root.FindViewById<TextView>(Resource.Id.files_waiting)!; var bar=root.FindViewById<LinearLayout>(Resource.Id.files_bar)!; bar.RemoveAllViews();
        line.Visibility=ViewStates.Gone;
        if(FilesJobs.Waiting is {} waiting) {
            line.Text=ClientText.Format(ClientKey.FilesPending,waiting.Items.Length,waiting.Name); line.Visibility=ViewStates.Visible;
            if(!Any) {
                Add(bar,ClientKey.Cancel,()=>{ FilesJobs.Waiting=null; Show(); });
                Add(bar,waiting.Copy ? ClientKey.FilesCopyHere : ClientKey.FilesMoveHere,Paste).Enabled=walker is { Query:"" } && waiting.Account==walker.Account &&
                    !waiting.Items.Any(i=>PathNames.Same(i.Path,walker.Path) || PathNames.RelativeUnderDropboxRoot(i.Path,walker.Path)!=null);
            }
        }
        foreach(var (label,act) in Offers([..ticked.Values]).Where(o=>InBar(o.Label))) Add(bar,label,act);
        for(int i=0;i<bar.ChildCount;i++) bar.GetChildAt(i)!.LayoutParameters=new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1);
        bar.Visibility=bar.ChildCount==0 ? ViewStates.Gone : ViewStates.Visible;
    }
    /// <summary>The menu of the ticked rows: what the bar has no room for.</summary>
    internal (string Label,Action Act)[]? Menu()=>!Any ? null :
        [..Offers([..ticked.Values]).Where(o=>!InBar(o.Label)).Select(o=>(ClientText.Get(o.Label),o.Act)),
            (ClientText.Get(ClientKey.SelectAll),()=>{ foreach(var row in rows()) ticked.TryAdd(row.Path,row); Drawn(); }),(ClientText.Get(ClientKey.Cancel),()=>Clear())];
    private static bool InBar(ClientKey label)=>label is ClientKey.FilesMove or ClientKey.Copy or ClientKey.FilesDelete;
    private Button Add(LinearLayout form,ClientKey label,Action act,Dialog? sheet=null)
    {
        var button=DetailSheet.Styled(ui,ClientText.Get(label),label==ClientKey.FilesDelete ? Resource.Attribute.shellDangerAction : Resource.Attribute.materialButtonStyle);
        button.Click+=(_,_)=>{ sheet?.Dismiss(); act(); }; form.AddView(button,ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.WrapContent); return button;
    }

    /// <summary>One item: its name, the place it lies in, which opens there, and its facts above everything that can be done with it.</summary>
    internal void Details(Target target)
    {
        // A long name belongs to the part that scrolls, so that it cannot push the buttons away.
        var details=DetailSheet.Create(ui,ClientText.Get(target.Item.Deleted==true ? ClientKey.FilesDeleted : target.Item.IsFolder ? ClientKey.FilesFolder : ClientKey.FilesFile),out var body,out _);
        ui.Label(target.Item.Name,body);
        var place=DetailSheet.Styled(ui,name+FolderPicker.ChosenRoot(target.Folder),Resource.Attribute.materialButtonStyle); place.Click+=(_,_)=>{ LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,nameof(ClientKey.FilesLocation)); details.Dismiss(); walker?.Navigate(target.Folder); }; body.AddView(place);
        ui.Label(FilesRows.Facts(ui,target),body);
        foreach(var (label,act) in Offers([target])) Add(body,label,act,details);
        details.Show();
    }
    // The offers of the Windows page for the same selection.
    private List<(ClientKey Label,Action Act)> Offers(Target[] items)
    {
        var offers=new List<(ClientKey,Action)>(); if(walker==null || items.Length==0) return offers;
        var account=walker.Account;
        if(items.Any(i=>i.Item.Deleted==true)) {
            if(!items.All(i=>i.Item.Deleted==true)) return offers;
            // By its path: Dropbox does not say whether a deleted item was a file or a folder.
            offers.Add((ClientKey.FilesRestore,()=>Start(account,ClientKey.FilesRestore,new ItemRestore(account,[..items.Select(i=>new VersionItem(i.Path))]))));
            Versions(); offers.Add((ClientKey.FilesDeletedWebsite,()=>Open(DropboxFolderLink.Deleted))); return offers;
        }
        bool bound=items.All(i=>!string.IsNullOrEmpty(i.Item.Id));
        if(items.Length==1) offers.Add((ClientKey.FilesOnline,()=>Open(items[0].Item.IsFolder ? DropboxFolderLink.Build(items[0].Path) : DropboxFolderLink.File(items[0].Folder,items[0].Item.Name))));
        if(bound) offers.Add((ClientKey.FilesLink,()=>Start(account,ClientKey.FilesLink,new ItemLink(account,[..items.Select(i=>i.Path)]))));
        offers.Add((ClientKey.FilesDownload,()=>Download(account,[..items.Select(i=>new VersionItem(i.Path))])));
        if(bound) {
            if(items.Length==1) offers.Add((ClientKey.Rename,()=>Rename(account,items[0])));
            offers.Add((ClientKey.FilesMove,()=>Wait(account,items,false))); offers.Add((ClientKey.Copy,()=>Wait(account,items,true)));
            offers.Add((ClientKey.FilesDelete,()=>Start(account,ClientKey.FilesDelete,new ItemDelete(account,Operands(items)))));
        }
        Versions();
        if(items is [{ Item.Preview:true } shown]) offers.Add((ClientKey.FilesPreview,()=>FilePreviewSheet.Show(ui,call,account,shown)));
        return offers;
        void Versions()
        {
            if(items is [{ Item.IsFolder:false } file]) offers.Add((ClientKey.FilesVersions,()=>FileVersionsSheet.Show(ui,call,account,file,
                rev=>Download(account,[new(file.Path,rev)]),rev=>Start(account,ClientKey.FilesRestore,new ItemRestore(account,[new(file.Path,rev)])))));
        }
    }
    private static LiveItem[] Operands(Target[] items)=>[..items.Select(i=>new LiveItem(i.Path,i.Item.Id ?? "",i.Item.Rev))];
    private void Start(string account,ClientKey label,IFileSelection request)=>Ask([request],name,()=>{ ui.Message(null); FilesJobs.Start(label,account,name,request,call); Jobs(); Clear(); });
    private void Download(string account,VersionItem[] items)=>ui.Run(async()=>{
        var target=await Folder(ClientKey.FilesDownload);
        if(target!=null) { foreach(var item in items) ticked.Remove(item.Path); Drawn(); }
        Begin(account,ClientKey.FilesDownload,target!=null ? new ItemDownload(account,items,target) : null);
    });
    /// <summary>Asks for a folder of the phone and uploads it into the folder on screen.</summary>
    internal void UploadFolder()
    {
        var (account,to)=(walker!.Account,walker.Path);
        ui.Run(async()=>Begin(account,ClientKey.FilesUploadFolder,await Folder(ClientKey.FilesUploadFolder) is {} source ? new ItemUpload(account,[new(source,PathNames.Child(to,Path.GetFileName(source)))]) : null));
    }
    /// <summary>Asks for files in Android's own window and uploads them into the folder on screen. A file without a usable name is left out and the reason is said.</summary>
    internal void UploadFiles()
    {
        var (account,to)=(walker!.Account,walker.Path); ui.Message(null);
        ui.Run(async()=>{
            var picked=(await SystemWindow.Files()).Select(file=>file.ToString()!).ToArray(); var refused=new HashSet<string>();
            // Another app answers for each name, so the screen does not wait for it.
            UploadEntry[] items=await Task.Run(()=>picked.Select(Named).OfType<UploadEntry>().ToArray());
            Begin(account,ClientKey.FilesUpload,items.Length!=0 ? new ItemUpload(account,items) : null);
            if(refused.Count!=0) Main.Shown?.Message(string.Join(System.Environment.NewLine,refused));
            UploadEntry? Named(string address)
            {
                // The host refuses the whole request for one place that Dropbox cannot have.
                try {
                    var place=PathNames.NormalizeInventoryPath(PathNames.Child(to,SelectedFiles.Describe(address).Name));
                    return RelativePaths.IsRespelled(place) ? throw new ArgumentException(global::SyncShark.Core.Contracts.Text.Get(TextKey.FailNameForbidden)) : new UploadEntry(address,place);
                }
                catch(Exception e) when(e is IOException or ArgumentException) { LogFiles.Result(nameof(ItemUpload),ApiResult.Failed,detail:global::SyncShark.Host.RunLog.FailureTag(e)); refused.Add(e.Message); return null; }
            }
        });
    }
    // Neither the page for a folder nor Android's window can give one without the access to all files.
    private async Task<string?> Folder(ClientKey title)
    {
        ui.Message(null); // Asking ends the message of this place; by the answer the user can be in another one.
        if(!FolderAccess.Allowed) { FolderAccess.OpenSettings(ui); return null; }
        return await PhoneChoice.Folder(ClientText.Get(title),Path.Combine(FolderAccess.SharedRoot,global::Android.OS.Environment.DirectoryDownloads!));
    }
    // The answer can come after the phone was turned; the page that is there then shows the action. Without a request the user picked nothing.
    private void Begin(string account,ClientKey label,IFileSelection? request)
    {
        if(request!=null) FilesJobs.Start(label,account,name,request,call);
        Main.Shown?.files.Answered();
    }
    // Asked for exactly the items about to be sent, so a retry never deletes or restores what an earlier answer did not cover.
    private void Ask(IReadOnlyList<IFileSelection> requests,string place,Action yes)
    {
        bool delete=requests[0] is ItemDelete;
        if(!delete && requests[0] is not ItemRestore) { yes(); return; }
        var (label,question)=delete ? (ClientKey.FilesDelete,ClientKey.FilesDeleteQuestion) : (ClientKey.FilesRestore,ClientKey.FilesRestoreQuestion);
        object what=!delete && requests is [{ Count:1 } only] ? PathNames.Name(only.PathAt(0)) : requests.Sum(r=>r.Count);
        DetailSheet.Confirmation(ui).SetTitle(ClientText.Get(label)).SetMessage(ClientText.Format(question,what,place))
            .SetPositiveButton(ClientText.Get(label),(_,_)=>yes(),danger:delete).SetNegativeButton(ClientText.Get(ClientKey.Cancel),(_,_)=>{}).Show();
    }
    private void Rename(string account,Target target)
    {
        var to=parent(target.Folder); var old=target.Item.Name;
        PairBrowser.AskName(ui,name+FolderPicker.ChosenRoot(target.Folder),leaf=>{
            if(leaf!=old) Start(account,ClientKey.Rename,new ItemMove(account,[new(Operands([target])[0],to,leaf)]));
            return Task.FromResult<string?>(null);
        },(ClientText.Get(ClientKey.Rename),ClientText.Get(ClientKey.RenameNewName),old));
    }
    private void Wait(string account,Target[] items,bool copy) { FilesJobs.Waiting=(account,name,Operands(items),copy); ticked.Clear(); Drawn(); }
    private void Paste()
    {
        if(walker==null || FilesJobs.Waiting is not {} waiting) return;
        FilesJobs.Waiting=null; var to=parent(walker.Path);
        var moves=waiting.Items.Where(i=>!PathNames.Same(PathNames.Parent(i.Path),to.Path)).Select(i=>new MoveEntry(i,to,PathNames.Name(i.Path))).ToArray();
        if(moves.Length!=0) Start(walker.Account,waiting.Copy ? ClientKey.Copy : ClientKey.FilesMove,new ItemMove(walker.Account,moves,waiting.Copy));
        if(moves.Length<waiting.Items.Length) ui.Message(ClientText.Format(ClientKey.FilesNoMove,waiting.Items.Length-moves.Length));
        Show();
    }
    private void Open(string link)
    {
        try { ui.StartActivity(new Intent(Intent.ActionView,global::Android.Net.Uri.Parse(link))); LogFiles.Result(nameof(Open),LogFiles.Requested); }
        catch(ActivityNotFoundException error) {
            LogFiles.Result(nameof(Open),ApiResult.Refused,detail:global::SyncShark.Host.RunLog.FailureTag(error));
            ui.Message(ui.GetString(Resource.String.request_not_completed));
        }
    }

    /// <summary>Makes a row for each action, of every account; a tap opens it. Afterwards an action repaints its own row.</summary>
    internal void Jobs()
    {
        var panel=root.FindViewById<LinearLayout>(Resource.Id.files_jobs)!; panel.RemoveAllViews();
        foreach(var job in FilesJobs.All) {
            var row=ListRow.Create(panel); row.Click+=(_,_)=>Details(job); panel.AddView(row);
            job.Shown=text=>{ ListRow.Bind(row,0,job.Totals,job.Name); if(text!=null) ui.Message(text); }; job.Shown(job.Unsaid); job.Unsaid=null;
        }
        Refill();
    }
    internal void Refill()=>refill?.Invoke();
    private void Details(FilesJobs.Entry job)
    {
        var details=DetailSheet.Create(ui,ClientText.Get(job.Label),out var body,out var buttons);
        Fill(); refill+=Fill; details.DismissEvent+=(_,_)=>refill-=Fill; details.Show();
        void Button(ClientKey label,Action act)=>Add(buttons,label,act,details).LayoutParameters!.Width=ViewGroup.LayoutParams.WrapContent;
        void Fill() {
            body.RemoveAllViews(); buttons.RemoveAllViews();
            foreach(var text in new[]{job.Totals,job.Name,job.Problems}) if(!string.IsNullOrEmpty(text)) ui.Label(text,body);
            if(job.Job.Running) { Button(ClientKey.Cancel,job.Job.Cancel); return; }
            if(job.Job.CanRetry) Button(ClientKey.FilesRetryFailed,()=>Ask(job.Job.Retryable,job.Name,()=>job.Job.Run()));
            Button(ClientKey.FilesDismiss,()=>{ FilesJobs.All.Remove(job); Jobs(); });
        }
    }
}
