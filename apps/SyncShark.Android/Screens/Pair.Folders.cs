using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private readonly FolderDraft folders = new();
    private readonly Dictionary<string,(FirstRunPolicy Winner,string Single,bool Appeared)> options = new(PathNames.Comparer);
    private PairBrowser browser;
    private void Browse(string path, string query = "", int? editorScroll = null, Bundle restored = null)
    {
        var returnTo = editorScroll ?? form.Scroll.ScrollY;
        var label = AccountName.Label(accounts,draft.ConnectionId);
        browser = PairBrowser.AccountRoot(ui,draft.ConnectionId,label);
        browser.Model=(address,child,refresh)=>FolderModel(SetExclusion.Remote,FolderPicker.ChosenRoot(address),child,refresh);
        browser.Children=address=>BrowseChildren(SetExclusion.Remote,FolderPicker.ChosenRoot(address));
        browser.Created=InvalidateFolders;
        BeginFolderPage(restored);
        browser.Show(path,query,keep => { EndFolderPage(keep); form.RestorePosition(returnTo); }, FolderPageChanged);
    }
    internal async Task<FolderStates> Preview(string id, params FolderStateChange[] changes) => ScreenHost.Value<FolderStates>(await ui.Host.Call(ScreenHost.Method(CommandKeys.PairsExclude),new SetExclusion(id,changes,Preview:true)));
    private LinearLayout pending;
    private void RenderExclusions()
    {
        pending = null;
        if (Fresh || Moving) ui.Label(ui.GetString(Fresh ? Resource.String.editor_unsaved : Resource.String.editor_moving),form.Fields);
        else {
            pending = new LinearLayout(ui) { Orientation=Orientation.Vertical }; form.Fields.AddView(pending); PendingRows();
        }
        ui.Label(ui.GetString(Resource.String.editor_ignore_help),form.Fields);
        ignoreField = form.Field(ClientText.Get(ClientKey.RulesLabel),ignores,false,!Moving,s=>ignores=s);
    }
    private void PendingRows()
    {
        if (pending == null) return;
        pending.RemoveAllViews();
        foreach (var path in saved.Rules.Exclusions.Select(r=>r.Path).Union(folders.Staged.Keys,PathNames.Comparer)) {
            bool staged = folders.Staged.TryGetValue(path,out var state);
            var prefix = ui.GetString(staged ? Resource.String.editor_pending : Resource.String.editor_saved_rule);
            var button = new Google.Android.Material.Button.MaterialButton(ui) {
                Text=string.Format(ui.GetString(Resource.String.editor_rule_row),prefix,path,FolderChangeText.StateName(state ?? folders.CurrentState(path),DeviceWords.Device)) };
            pending.AddView(button); button.Click+=(_,_)=>ui.Run(()=>EditFolder(path));
            button.LongClick+=(_,e)=>{e.Handled=true; HistoryMenu.Show(button,()=>((PairActivity)ui).History(saved.Id,path,true));};
        }
    }
    private async Task EditFolder(string path, bool appeared = false)
    {
        var data = await Preview(saved.Id,new FolderStateChange(path));
        var row = FolderChangeBatch.Match(data.Rows,[path],DeviceWords.Device).Single(); if (!Alive || appeared && !row.Appeared) return;
        var form = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        ui.Label(ClientText.Format("FolderCurrent",FolderChangeText.StateName(row.Displayed,DeviceWords.Device)),form);
        var selected = appeared ? FolderStateChange.Synced : folders.Staged.GetValueOrDefault(path) ?? row.Displayed;
        if (row.Reachable.Count == 0) return;
        var chooser = new EditorChoice(ui,form,ui.GetString(Resource.String.folder_state),row.Reachable.Select(v => FolderChangeText.StateName(v,DeviceWords.Device)).ToArray(),row.Reachable.ToList().IndexOf(selected));
        var settings = new LinearLayout(ui) { Orientation = Orientation.Vertical }; form.AddView(settings);
        var (a,b,_) = options.GetValueOrDefault(path,(FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide,row.Appeared));
        b ??= FirstSyncChoice.DefaultOneSide;
        void ShowOptions() => settings.Visibility = chooser.Index >= 0 && FolderChangeBatch.OffersChoices(row.Displayed,row.Reachable[chooser.Index]) ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Gone;
        ChoiceFields(settings,a,b,(w,s) => { a=w; b=s; }); ShowOptions(); chooser.Changed += ShowOptions;
        DetailSheet.Confirmation(ui).SetTitle(path).SetView(form).SetNegativeButton(Resource.String.cancel, (_,_) => {}).SetPositiveButton(Resource.String.apply_to_draft, (_,_) => ui.Run(() => {
            var target = row.Reachable[chooser.Index]; bool choices = FolderChangeBatch.OffersChoices(row.Displayed,target);
            if (choices) Effect(a,b);
            folders.Stage(path,target,row.Appeared); options[path] = (a,choices ? b : null,row.Appeared);
            Render(); return Task.CompletedTask;
        })).Show();
    }
    private async Task<bool> SaveFolders()
    {
        if (folders.Staged.Count == 0) return true;
        var rows = folders.Staged.Select(r => { var o = options.GetValueOrDefault(r.Key); return (Path:r.Key,State:r.Value,Differs:o.Single == null ? null : FirstSyncChoice.DiffersValue(o.Winner),OneSide:o.Single); }).ToArray();
        var request=FolderChangeBatch.Batch(saved.Id,rows,null,null);
        var preview=request with {Siblings=listings.Siblings(saved,request.Rows),ExpectedRoots=saved.Roots};
        var planned = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsExclude),preview);
        if (!await CheckFolderReply(planned,preview)) return false;
        var data = ScreenHost.Value<FolderStates>(planned.Value);
        var matched = FolderChangeBatch.Match(data.Rows,preview.Rows,DeviceWords.Device).ToArray();
        var text = matched.Select((r,i) => string.Join("\n",r.Path,FolderChangeText.StateName(r.Displayed,DeviceWords.Device) + " â†’ " + FolderChangeText.StateName(r.State,DeviceWords.Device),FolderChangeText.Explanation(r.Outcome,DeviceWords.Device,DeviceWords.Bin),FolderChangeText.Counts(r),FolderChangeText.Nested(r), rows[i].OneSide == null ? "" : Effect(options[r.Path].Winner,rows[i].OneSide)).TrimEnd());
        if (Alive) ui.Message(null, Resource.String.editor_preview_changed);
        if (await Confirm(ui,ui.GetString(Resource.String.save_question),string.Join("\n\n",text),ui.GetString(Resource.String.save)) != 1) return false;
        var batch = FolderChangeBatch.Batch(saved.Id,rows,null,FolderChangeBatch.Outcomes(matched)) with {Siblings=data.Siblings,ExpectedRoots=saved.Roots};
        var result = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsExclude),batch);
        if (!await CheckFolderReply(result,batch)) return false;
        var stored = ScreenHost.Value<FolderStates>(result.Value); var index = FolderDraft.Index(stored.Rules.Exclusions); folders.Clear(); folders.Load(index.States,index.Below); saved = saved with { Rules = stored.Rules }; return true;
    }
    private async Task<bool> CheckFolderReply(ApiResult result,SetExclusion request)
    {
        if (result.IsOk()) return true;
        if (result.Status == ApiResult.Stale) {
            InvalidateFolders(); treeFocus.Clear();
            await Open(null,saved.Id,null);
            ui.Message(ui.GetString(Resource.String.editor_roots_reloaded));
        } else if (result.Status == ApiResult.Refused && result.Reason == ApiResult.Stale) {
            InvalidateFolders(); Render();
            ui.Message(ui.GetString(Resource.String.editor_preview_changed));
        } else {
            ScreenHost.CheckSave(result);
            var reason = ScreenHost.Failure(result);
            throw new WarningException(FolderChangeText.LocalOnlyFailure(result,request,reason,DeviceWords.Device) ?? reason);
        }
        return false;
    }
    private void StoreFolders(Bundle state)
    {
        var paths = folders.Staged.Keys.ToArray(); state.PutStringArray("paths",paths); foreach (var p in paths) { var row = new Bundle(); var o = options.GetValueOrDefault(p); row.PutString("state",folders.Staged[p]); row.PutString("single",o.Single); row.PutInt("winner",(int)o.Winner); row.PutBoolean("appeared",o.Appeared); state.PutBundle("folder:"+p,row); }
    }
    private static (FirstRunPolicy Winner,string Single,bool Appeared) FolderOptions(Bundle row) =>
        ((FirstRunPolicy)row.GetInt("winner"),row.GetString("single"),row.GetBoolean("appeared"));
    private void RestoreFolders(Bundle state)
    {
        var snapshot = new Dictionary<string,string>(PathNames.Comparer);
        foreach (var p in state?.GetStringArray("paths") ?? []) {
            var row = state.GetBundle("folder:"+p); snapshot.Add(p,row.GetString("state"));
            options[p] = FolderOptions(row);
        }
        folders.RestoreStaged(snapshot);
    }
}
