using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Cancellable Dropbox account folder chooser.</summary>
internal sealed class PairBrowser(ScreenActivity ui, string account, string accountLabel)
{
    private Func<string,object,CancellationToken,Func<JsonElement,Task>,Task<ApiResult>> Call { get; init; } = HostRequest;
    private static Task<ApiResult> HostRequest(string method,object input,CancellationToken token,Func<JsonElement,Task> page) =>
        new ScreenHost(token).Request(method,input,page);
    private Action<string> finish;
    private Button choose, up, create;
    private LinearLayout crumbs;
    private string notice;
    private ProgressBar progress;
    private EditText search;
    private ListView list;
    private TextView location, status;

    private string path;
    private (string Label,string Path)[] destinations = [];
    private CancellationTokenSource current;
    private bool loaded;
    /// <summary>Account-scoped root choice; returns an account-relative path, or null on Cancel/Back.</summary>
    internal static PairBrowser AccountRoot(ScreenActivity ui,string account,string label,
        Func<string,object,CancellationToken,Func<JsonElement,Task>,Task<ApiResult>> request = null) => new(ui,account,label) { Call=request ?? HostRequest };

    internal void Store(Bundle state)
    {
        if (finish == null) return;
        state.PutString("browserPath",path); state.PutString("browserQuery",search.Text);
    }
    internal void Show(string start, string query, Action<string> selected)
    {
        path = (start ?? "").Trim('/');
        finish = selected;
        ui.StartPage(accountLabel,false);
        var root = ui.LayoutInflater.Inflate(Resource.Layout.folder_task,ui.Page,false); ui.Page.AddView(root);
        location=root.FindViewById<TextView>(Resource.Id.folder_location); status=root.FindViewById<TextView>(Resource.Id.folder_message);
        list=root.FindViewById<ListView>(Resource.Id.folder_children); progress=root.FindViewById<ProgressBar>(Resource.Id.folder_progress);
        var box=root.FindViewById<Google.Android.Material.TextField.TextInputLayout>(Resource.Id.folder_search_box);
        box.Hint=ClientText.Get(ClientKey.FilesSearch);
        search=root.FindViewById<EditText>(Resource.Id.folder_query); search.Text=query ?? "";
        choose=root.FindViewById<Button>(Resource.Id.folder_select);
        BindNavigation(root);
        choose.Text=ui.GetString(Resource.String.picker_select);
        choose.Click+=(_,_)=>{if(choose.Enabled && loaded) Close(path);};
        root.FindViewById<Button>(Resource.Id.folder_cancel).Click+=(_,_)=>Close(null);
        search.TextChanged+=(_,_)=>Refresh();
        list.ItemClick+=(_,e)=>{if(e.Position>=0 && e.Position<destinations.Length) Navigate(destinations[e.Position].Path);};
        Refresh();
    }
    private void BindNavigation(View root)
    {
        up=root.FindViewById<Button>(Resource.Id.folder_up);
        create=root.FindViewById<Button>(Resource.Id.folder_new);
        crumbs=root.FindViewById<LinearLayout>(Resource.Id.folder_crumbs);
        up.Click+=(_,_)=>Navigate(PathNames.Parent(path));
        create.Click+=(_,_)=>AskName(ui,FolderPicker.ChosenRoot(path),CreateChild);
    }
    private void Navigation()
    {
        up.Enabled=path.Length!=0;
        create.Enabled=loaded && search.Text.Length==0;
        crumbs.RemoveAllViews();
        void Crumb(string label,string target) {
            var button=new Google.Android.Material.Button.MaterialButton(ui);
            button.Text=label; button.Enabled=target!=path; button.Click+=(_,_)=>Navigate(target); crumbs.AddView(button);
        }
        Crumb(ui.GetString(Resource.String.picker_root),"");
        string parent="";
        foreach(var part in path.Split('/',StringSplitOptions.RemoveEmptyEntries)) { parent=PathNames.Child(parent,part); Crumb(part,parent); }
    }
    private async Task<string> CreateChild(string name)
    {
        var parent=path;
        ApiResult result;
        try { result=await Call(ScreenHost.Method(nameof(CreateFolder)),new CreateFolder(account,parent,name),ui.Token,null); }
        catch(Exception e) when(e is JsonException or InvalidOperationException or System.IO.IOException or System.ComponentModel.WarningException or System.OperationCanceledException) {
            if(finish!=null && !ui.IsDestroyed && !ui.Token.IsCancellationRequested && parent==path) Recheck();
            return null;
        }
        if(finish==null || ui.IsDestroyed || parent!=path) return null;
        if(result.Status==ApiResult.Conflict) return ui.GetString(Resource.String.picker_conflict);
        if(result.IsOk()) { Navigate(ScreenHost.Value<string>(result.Value).Trim('/')); return null; }
        if(result.Status!=ApiResult.Unknown) return ScreenHost.Failure(result);
        // Re-list this exact parent rather than resubmitting an operation with an uncertain outcome.
        Recheck(); return null;
    }
    private void Recheck() { notice=ui.GetString(Resource.String.picker_uncertain); Refresh(); }

    internal static void AskName(Activity activity,string destination,Func<string,Task<string>> createChild)
    {
        var field=new Google.Android.Material.TextField.TextInputLayout(activity);
        var input=new Google.Android.Material.TextField.TextInputEditText(activity); input.Id = Resource.Id.picker_child_name; input.SetSingleLine();
        field.Hint=activity.GetString(Resource.String.picker_name); field.AddView(input);
        var dialog=new Google.Android.Material.Dialog.MaterialAlertDialogBuilder(activity).SetTitle(Resource.String.picker_new)
            .SetMessage(destination).SetView(field).SetNegativeButton(Resource.String.cancel,(_,_)=>{})
            .SetPositiveButton(Resource.String.picker_create,(_,_)=>{}).Create();
        dialog.Show(); var button=dialog.GetButton((int)global::Android.Content.DialogButtonType.Positive);
        button.Click+=async (_,_)=>{
            var name=input.Text;
            if(string.IsNullOrWhiteSpace(name) || !PathNames.IsSingleSegment(name)) { field.Error=activity.GetString(Resource.String.picker_invalid); return; }
            button.Enabled=false; dialog.SetCancelable(false); dialog.GetButton((int)global::Android.Content.DialogButtonType.Negative).Enabled=false;
            try {
                var error=await createChild(name);
                if(error==null) dialog.Dismiss(); else field.Error=error;
            } catch(Exception e) when(e is System.ComponentModel.WarningException or JsonException or InvalidOperationException or System.IO.IOException or System.OperationCanceledException) {
                field.Error=activity.GetString(Resource.String.request_not_completed);
            } finally { if(dialog.IsShowing) { button.Enabled=true; dialog.SetCancelable(true); dialog.GetButton((int)global::Android.Content.DialogButtonType.Negative).Enabled=true; } }
        };
    }
    private sealed class Items(ScreenActivity ui,(string Label,string Path)[] rows,bool searching)
        : ArrayAdapter<string>(ui,Resource.Layout.folder_child,rows.Select(r=>searching?r.Path:r.Label).ToArray())
    {
        public override View GetView(int position,View recycled,ViewGroup parent)
        {
            var label=(TextView)base.GetView(position,recycled,parent);
            label.SetCompoundDrawablesRelativeWithIntrinsicBounds(Resource.Drawable.ic_pairs,0,Resource.Drawable.ic_chevron,0);
            return label;
        }
    }
    private void Close(string chosen)
    {
        var callback=finish; Detach(); callback?.Invoke(chosen);
    }
    internal void Detach() { finish=null; current?.Cancel(); }
    internal void Back() => Close(null);
    private void Navigate(string next) { path = next; if (search.Text.Length != 0) search.Text = ""; else Refresh(); }
    private void Refresh()
    {
        current?.Cancel(); var request = CancellationTokenSource.CreateLinkedTokenSource(ui.Token); current = request;
        ui.Run(async () => { try { await Read(request); } finally { if (current == request) current = null; request.Dispose(); } }, request.Token);
    }
    private async Task Read(CancellationTokenSource request)
    {
        var token = request.Token; var here = path; var query = search.Text.Trim();
        loaded = false; destinations = []; list.Adapter = null;
        Navigation(); choose.Enabled = false; progress.Visibility=ViewStates.Visible;
        var root = FolderPicker.Location(null);
        location.Text = root.TrimEnd('/') + "/" + here; status.Text = ClientText.Get("LoadingRows");
        var rows = new List<FolderChild>();
        Task Add(JsonElement frame) { var chunk = ScreenHost.Value<FolderChild[]>(frame); rows.AddRange(chunk); return Task.CompletedTask; }
        ApiResult result;
        try {
            result = query.Length != 0 ? await Call("item.search",FolderPicker.Search(account,root,query),token,Add) :
                await Call(ScreenHost.Method(nameof(FolderChildren)),new FolderChildren(null,null,here,Paged:true,Account:account),token,Add);
            if (token.IsCancellationRequested) return;
            if (result.IsOk()) ScreenHost.Value<FolderCursor>(result.Value);
            var names = StringComparer.CurrentCultureIgnoreCase;
            var found = query.Length == 0 ? FolderPicker.ListOrder(FolderPicker.Listable(rows).Where(r => r.IsFolder),names).Select(r => (Label:r.Name,Path:PathNames.Child(here,r.Name))) :
                FolderPicker.ResultOrder(FolderPicker.Listable(rows).Where(r=>r.IsFolder).Select(r => (Label:r.Name,Path:PathNames.RelativeUnderDropboxRoot(PathNames.TrimDropboxRoot(root),PathNames.RootedDropboxPath("/"+(r.Folder??""),r.Name)))).Where(r => r.Path != null),r => r.Label,r => r.Path,names);
            var display = destinations = found.ToArray(); list.Adapter = new Items(ui,display,query.Length!=0);
            loaded = result.IsOk(); choose.Enabled = loaded && query.Length == 0;
            create.Enabled = loaded && query.Length == 0;
            status.Text = loaded && notice != null ? notice : loaded ? display.Length == 0 ? ui.GetString(Resource.String.editor_empty) : "" : (result.Status == ApiResult.Partial ? ui.GetString(Resource.String.editor_partial) : ScreenHost.DisplayRefusal(result) ?? ui.GetString(Resource.String.request_not_completed));
            if(loaded) notice=null;
        } catch (Exception e) when (e is JsonException or InvalidOperationException or System.ComponentModel.WarningException) { if (!token.IsCancellationRequested) status.Text = ui.GetString(Resource.String.request_not_completed); }
        finally { if (!token.IsCancellationRequested) progress.Visibility=ViewStates.Gone; }
    }
}
