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
    private Button choose;
    private View root, create;
    internal Func<string,FolderChild,Action,FolderRow> Model;
    internal Func<string,Task<FolderChild[]>> Children;
    internal Action Created;
    private string notice;
    private ProgressBar progress;
    private EditText search;
    private FolderItems items;
    private TextView status;

    private string path;
    private (FolderChild Child,string Path)[] destinations = [];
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
        root = ui.LayoutInflater.Inflate(Resource.Layout.folder_task,ui.Page,false); ui.Page.AddView(root);
        status=root.FindViewById<TextView>(Resource.Id.folder_message);
        items=new(root,Navigate); progress=root.FindViewById<ProgressBar>(Resource.Id.folder_progress);
        search=FolderNavigation.Search(root,query,Refresh);
        choose=root.FindViewById<Button>(Resource.Id.folder_select);
        BindNavigation(root);
        choose.Text=ui.GetString(Resource.String.picker_select);
        choose.Click+=(_,_)=>{if(choose.Enabled && loaded) Close(path);};
        root.FindViewById<Button>(Resource.Id.folder_cancel).Click+=(_,_)=>Close(null);
        Refresh();
    }
    private void BindNavigation(View root)
    {
        create=root.FindViewById(Resource.Id.folder_new);
        create.Click+=(_,_)=>AskName(ui,FolderPicker.ChosenRoot(path),CreateChild);
    }
    private void Navigation() {
        create.Enabled=loaded && search.Text.Length==0;
        FolderNavigation.Crumbs(root,ui.GetString(Resource.String.picker_root),"",path,PathNames.Child,Navigate);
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
        if(result.IsOk()) { Created?.Invoke(); Navigate(ScreenHost.Value<string>(result.Value).Trim('/')); return null; }
        if(result.Status!=ApiResult.Unknown) return ScreenHost.Failure(result);
        // Re-list this exact parent rather than resubmitting an operation with an uncertain outcome.
        Recheck(); return null;
    }
    private void Recheck() { Created?.Invoke(); notice=ui.GetString(Resource.String.picker_uncertain); Refresh(); }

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
    private void Paint() {
        items.Update(destinations,search.Text.Length!=0,Model,Paint);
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
        loaded = false; destinations = []; Paint();
        Navigation(); choose.Enabled = false; progress.Visibility=ViewStates.Visible;
        status.Text = ClientText.Get("LoadingRows");
        var rows = new List<FolderChild>();
        Task Add(JsonElement frame) { var chunk = ScreenHost.Value<FolderChild[]>(frame); rows.AddRange(chunk); return Task.CompletedTask; }
        ApiResult result;
        try {
            if(query.Length==0 && Children!=null) {
                rows.AddRange(await Children(here)); result=new ApiResult(ApiResult.Ok);
            } else {
                result=query.Length!=0 ? await Call("item.search",FolderPicker.Search(account,FolderPicker.ChosenRoot(here),query),token,Add) :
                    await Call(ScreenHost.Method(nameof(FolderChildren)),new FolderChildren(null,null,here,Paged:true,Account:account),token,Add);
                if(result.IsOk()) ScreenHost.Value<FolderCursor>(result.Value);
            }
            if(token.IsCancellationRequested)return;
            destinations=Results(rows,here,query); Paint();
            loaded = result.IsOk(); choose.Enabled = loaded && query.Length == 0;
            create.Enabled = loaded && query.Length == 0;
            status.Text = loaded && notice != null ? notice : loaded ? destinations.Length == 0 ? ui.GetString(Resource.String.editor_empty) : "" : (result.Status == ApiResult.Partial ? ui.GetString(Resource.String.editor_partial) : ScreenHost.DisplayRefusal(result) ?? ui.GetString(Resource.String.request_not_completed));
            if(loaded) notice=null;
        } catch (Exception e) when (e is JsonException or InvalidOperationException or System.ComponentModel.WarningException or System.IO.IOException or UnauthorizedAccessException) { if (!token.IsCancellationRequested) status.Text = ui.GetString(Resource.String.request_not_completed); }
        finally { if (!token.IsCancellationRequested) progress.Visibility=ViewStates.Gone; }
    }
    private static (FolderChild Child,string Path)[] Results(List<FolderChild> rows,string here,string query)
    {
        var names=StringComparer.CurrentCultureIgnoreCase;var children=FolderPicker.Listable(rows).Where(r=>r.IsFolder);
        if(query.Length==0)return FolderPicker.ListOrder(children,names).Select(r=>(r,PathNames.Child(here,r.Name))).ToArray();
        var found=children.Select(r=>(Child:r,Path:FolderPicker.Found(r,FolderPicker.Location(null)))).Where(r=>r.Path!=null);
        return FolderPicker.ResultOrder(found,r=>r.Child.Name,r=>r.Path,names).ToArray();
    }

}
