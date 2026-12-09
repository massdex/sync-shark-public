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
    private AlertDialog dialog;
    private EditText search;
    private ListView list;
    private TextView location, status;
    private Button up;
    private string path;
    private string[] destinations = [];
    private CancellationTokenSource current;
    private bool loaded;
    internal void Store(Bundle state)
    {
        if (dialog?.IsShowing != true) return;
        state.PutString("browserSide",side); state.PutString("browserPath",path); state.PutString("browserQuery",search.Text);
    }
    internal void Show(string start, string query, Action<string> selected)
    {
        path = start ?? "";
        var form = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        location = ui.Label("",form); up = new Button(ui) { Text = ui.GetString(Resource.String.editor_parent) }; form.AddView(up);
        search = new EditText(ui) { Hint = ClientText.Get("FilesSearch"), Text = query ?? "" }; search.SetSingleLine(true);
        if (side != OptionKeys.LocalValue) form.AddView(search);
        status = ui.Label("",form); list = new ListView(ui); form.AddView(list);
        dialog = new AlertDialog.Builder(ui).SetTitle(side == OptionKeys.LocalValue ? ui.GetString(Resource.String.browse_phone_folders) : accountLabel).SetView(form)
            .SetNegativeButton(Resource.String.cancel, (_,_) => {}).SetPositiveButton(pair == null ? ClientText.Get("ChooseDropboxFolder") : ui.GetString(Resource.String.edit_this_folder), (_,_) => { if (loaded) selected(path); }).Create();
        dialog.DismissEvent += (_,_) => current?.Cancel();
        dialog.KeyPress += (_,e) => { if (e.KeyCode == Keycode.Back && (path.Length != 0 || search.Text.Length != 0)) { e.Handled = true; if (e.Event.Action == KeyEventActions.Up) Parent(); } else e.Handled = false; };
        up.Click += (_,_) => Parent(); search.TextChanged += (_,_) => Refresh();
        list.ItemClick += (_,e) => { if (e.Position < destinations.Length) Navigate(destinations[e.Position]); };
        dialog.Show(); Refresh();
    }
    private void Navigate(string next) { path = next; if (search.Text.Length != 0) search.Text = ""; else Refresh(); }
    private void Parent() { if (search.Text.Length != 0) search.Text = ""; else Navigate(PathNames.Parent(path)); }
    private void Refresh()
    {
        current?.Cancel(); var request = CancellationTokenSource.CreateLinkedTokenSource(ui.Token); current = request;
        ui.Run(async () => { try { await Read(request); } finally { if (current == request) current = null; request.Dispose(); } }, request.Token);
    }
    private async Task Read(CancellationTokenSource request)
    {
        var token = request.Token; var host = new ScreenHost(token); var here = path; var query = search.Text.Trim();
        loaded = false; destinations = []; list.Adapter = null;
        var choose = dialog.GetButton((int)global::Android.Content.DialogButtonType.Positive); choose.Enabled = false;
        var root = side == OptionKeys.LocalValue ? pair.LocalRoot : FolderPicker.Location(pair);
        location.Text = root.TrimEnd('/') + "/" + here; up.Enabled = here.Length != 0 || query.Length != 0; status.Text = ClientText.Get("LoadingRows");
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
            var display = found.ToArray(); destinations = display.Select(r => r.Path).ToArray(); list.Adapter = new ArrayAdapter<string>(ui,global::Android.Resource.Layout.SimpleListItem1,display.Select(r => query.Length == 0 ? r.Label : r.Path).ToArray());
            loaded = result.IsOk(); choose.Enabled = loaded && query.Length == 0 && (pair == null || path.Length != 0);
            status.Text = loaded ? display.Length == 0 ? ui.GetString(Resource.String.editor_empty) : "" : (result.Status == ApiResult.Partial ? ui.GetString(Resource.String.editor_partial) : ScreenHost.DisplayRefusal(result) ?? ui.GetString(Resource.String.request_not_completed));
        } catch (Exception e) when (e is JsonException or InvalidOperationException or System.ComponentModel.WarningException) { if (!token.IsCancellationRequested) status.Text = ui.GetString(Resource.String.request_not_completed); }
    }
}
