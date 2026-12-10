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
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>One cancellable folder chooser, browsing either an account or one side of a saved pair.</summary>
internal sealed class PairBrowser(ScreenActivity ui, PairDef pair, string side, string account, string accountLabel)
{
    private Action<string> finish;
    private Button choose;
    private ProgressBar progress;
    private EditText search;
    private ListView list;
    private TextView location, status;

    private string path;
    private string[] destinations = [];
    private CancellationTokenSource current;
    private bool loaded;
    internal void Store(Bundle state)
    {
        if (finish == null) return;
        state.PutString("browserSide",side); state.PutString("browserPath",path); state.PutString("browserQuery",search.Text);
    }
    internal void Show(string start, string query, Action<string> selected)
    {
        path = start ?? "";
        finish = selected;
        ui.StartPage(side == OptionKeys.LocalValue ? ui.GetString(Resource.String.browse_phone_folders) : accountLabel,false);
        var root = ui.LayoutInflater.Inflate(Resource.Layout.folder_task,ui.Page,false); ui.Page.AddView(root);
        location=root.FindViewById<TextView>(Resource.Id.folder_location); status=root.FindViewById<TextView>(Resource.Id.folder_message);
        list=root.FindViewById<ListView>(Resource.Id.folder_children); progress=root.FindViewById<ProgressBar>(Resource.Id.folder_progress);
        var box=root.FindViewById<Google.Android.Material.TextField.TextInputLayout>(Resource.Id.folder_search_box);
        box.Hint=ClientText.Get(ClientKey.FilesSearch); box.Visibility=side==OptionKeys.LocalValue?ViewStates.Gone:ViewStates.Visible;
        search=root.FindViewById<EditText>(Resource.Id.folder_query); search.Text=query ?? "";
        choose=root.FindViewById<Button>(Resource.Id.folder_select);
        choose.Text=pair == null ? ClientText.Get(ClientKey.ChooseDropboxFolder) : ui.GetString(Resource.String.edit_this_folder);
        choose.Click+=(_,_)=>{if(choose.Enabled && loaded) Close(path);};
        root.FindViewById<Button>(Resource.Id.folder_cancel).Click+=(_,_)=>Close(null);
        search.TextChanged+=(_,_)=>Refresh();
        list.ItemClick+=(_,e)=>{if(e.Position<destinations.Length)Navigate(destinations[e.Position]);};
        Refresh();
    }
    private void Close(string chosen)
    {
        var callback=finish; Detach(); callback?.Invoke(chosen);
    }
    internal void Detach() { finish=null; current?.Cancel(); }
    internal void Back()
    {
        if (search.Text.Length != 0) search.Text="";
        else if (path.Length != 0) Navigate(PathNames.Parent(path));
        else Close(null);
    }
    private void Navigate(string next) { path = next; if (search.Text.Length != 0) search.Text = ""; else Refresh(); }
    private void Refresh()
    {
        current?.Cancel(); var request = CancellationTokenSource.CreateLinkedTokenSource(ui.Token); current = request;
        ui.Run(async () => { try { await Read(request); } finally { if (current == request) current = null; request.Dispose(); } }, request.Token);
    }
    private async Task Read(CancellationTokenSource request)
    {
        var token = request.Token; var host = new ScreenHost(token); var here = path; var query = search.Text.Trim();
        loaded = false; destinations = []; list.Adapter = null;
        choose.Enabled = false; progress.Visibility=ViewStates.Visible;
        var root = side == OptionKeys.LocalValue ? pair.LocalRoot : FolderPicker.Location(pair);
        location.Text = root.TrimEnd('/') + "/" + here; status.Text = ClientText.Get("LoadingRows");
        var rows = new List<FolderChild>();
        Task Add(JsonElement frame) { var chunk = ScreenHost.Value<FolderChild[]>(frame); rows.AddRange(chunk); return Task.CompletedTask; }
        ApiResult result;
        try {
            result = query.Length != 0 ? await host.Request("item.search",FolderPicker.Search(account,root,query),Add) :
                await host.Request("folder.children",new FolderChildren(pair?.Id,pair == null ? null : side,here,Paged:true,Account:pair == null ? account : null),Add);
            if (token.IsCancellationRequested) return;
            if (pair != null && query.Length == 0 && (result.Status is ApiResult.Ok or ApiResult.Partial) && result.Value != null) rows.AddRange(ScreenHost.Value<FolderChild[]>(result.Value));
            else if (result.IsOk()) ScreenHost.Value<FolderCursor>(result.Value);
            var names = StringComparer.CurrentCultureIgnoreCase;
            var found = query.Length == 0 ? FolderPicker.ListOrder(FolderPicker.Listable(rows).Where(r => r.IsFolder),names).Select(r => (Label:r.Name,Path:PathNames.Child(here,r.Name))) :
                FolderPicker.ResultOrder(rows.Select(r => (Label:r.Name,Path:FolderPicker.Found(r,root))).Where(r => r.Path != null),r => r.Label,r => r.Path,names);
            var display = found.ToArray(); destinations = display.Select(r => r.Path).ToArray(); list.Adapter = new ArrayAdapter<string>(ui,Resource.Layout.folder_child,display.Select(r => query.Length == 0 ? r.Label : r.Path).ToArray());
            loaded = result.IsOk(); choose.Enabled = loaded && query.Length == 0 && (pair == null || path.Length != 0);
            status.Text = loaded ? display.Length == 0 ? ui.GetString(Resource.String.editor_empty) : "" : (result.Status == ApiResult.Partial ? ui.GetString(Resource.String.editor_partial) : ScreenHost.DisplayRefusal(result) ?? ui.GetString(Resource.String.request_not_completed));
        } catch (Exception e) when (e is JsonException or InvalidOperationException or System.ComponentModel.WarningException) { if (!token.IsCancellationRequested) status.Text = ui.GetString(Resource.String.request_not_completed); }
        finally { if (!token.IsCancellationRequested) progress.Visibility=ViewStates.Gone; }
    }
}
