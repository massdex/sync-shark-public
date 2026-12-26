using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private readonly FolderDraft folders = new();
    private readonly Dictionary<string,(FirstRunPolicy Winner,string Single)> options = new(PathNames.Comparer);
    /// <summary>The first-sync choices of one staged folder; every folder starts with the defaults the question shows.</summary>
    private (FirstRunPolicy Winner,string Single) Options(string path) => options.GetValueOrDefault(path,(FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide));
    private PairBrowser? browser;
    private void Browse(string path, string query = "", int? editorScroll = null, Bundle? restored = null)
    {
        var returnTo = editorScroll ?? form.Scroll.ScrollY;
        var label = AccountName.Label(accounts,draft.ConnectionId);
        browser = PairBrowser.AccountRoot(ui,draft.ConnectionId,label);
        browser.Model=(address,child,refresh)=>FolderModel(SetExclusion.Remote,FolderPicker.ChosenRoot(address),child,refresh);
        browser.Children=address=>BrowseChildren(SetExclusion.Remote,FolderPicker.ChosenRoot(address));
        browser.Created=InvalidateFolders;
        browser.Syncs=!Fresh && !Moving;
        BeginFolderPage(restored);
        browser.Show(path,query,keep => { EndFolderPage(keep); form.RestorePosition(returnTo); }, FolderPageChanged);
    }
    internal async Task<FolderStates> Preview(string id, params FolderStateChange[] changes) => ScreenHost.Value<FolderStates>(await ui.Host.Call(ScreenHost.Method(CommandKeys.PairsExclude),new SetExclusion(id,changes,Preview:true)));
    private LinearLayout? pending, rules;
    private void RenderExclusions()
    {
        if (Moving) ui.Label(ui.GetString(Resource.String.editor_moving),form.Fields);
        ignoreField = form.Field(ClientText.Get(ClientKey.RuleInputHint),typedRule,true,!Moving,s=>{ typedRule=s; Bar(); });
        ((Google.Android.Material.TextField.TextInputLayout)ignoreField.Parent!.Parent!).PlaceholderText = ClientText.Get(ClientKey.RuleExample);
        ui.Label(ClientText.Get(ClientKey.RulesHint),form.Fields).SetTextAppearance(Resource.Style.RowText);
        form.Button(ClientText.Get(ClientKey.Add),() => { if (AddRules(typedRule)) ignoreField.Text = ""; }).Enabled = !Moving;
        rules = form.Card(ClientText.Get(ClientKey.RulesLabel)); RuleRows();
        var common = form.Card(ClientText.Get(ClientKey.CommonRules));
        foreach (var (label,detail,values) in new (ClientKey,ClientKey?,ClientKey)[] { (ClientKey.TempRules,null,ClientKey.TempRuleValues), (ClientKey.WindowsRules,ClientKey.WindowsRulesDetail,ClientKey.WindowsRuleValues), (ClientKey.NodeRules,null,ClientKey.NodeRuleValues) })
            Row(common,ClientText.Get(label),detail is {} more ? ClientText.Get(more) : null,GlyphPaths.Add,ClientKey.Add,() => AddRules(ClientText.Get(values)));
        pending = Moving || Fresh ? null : form.Card(ClientText.Get(ClientKey.ExclusionListLabel));
        // The rows show ticks made before, and a choice in a row is made over them.
        if (projectUnchanged) Start(async () => { await StageTicks(); if (Alive) PendingRows(); }); else PendingRows();
    }
    // A row of the Exclusions tab, with one action when the rules can change.
    private global::Android.Views.View Row(LinearLayout card,string title,string? detail,string? sign = null,ClientKey action = default,Action? tap = null)
    {
        var row = ListRow.Create(card); ListRow.Bind(row,null,title,detail); row.SetPaddingRelative(0,0,0,0);
        row.FindViewById(Resource.Id.row_icon)!.Visibility = global::Android.Views.ViewStates.Gone;
        if (string.IsNullOrEmpty(detail)) row.FindViewById(Resource.Id.row_detail)!.Visibility = global::Android.Views.ViewStates.Gone;
        if (tap != null && sign != null && !Moving) {
            var button = PairEditorView.Sign(ui,ListRow.Trailing(row),sign,ClientText.Get(action),_=>tap());
            button.ContentDescription = string.Join(ui.GetString(Resource.String.row_separator),ClientText.Get(action),title);
        }
        card.AddView(row); return row;
    }
    private void RuleRows()
    {
        if (rules == null) return;
        rules.RemoveAllViews();
        var list = IgnoreRule.ParseForEdit(ignores);
        if (list.Count == 0) ui.Label(ClientText.Get(ClientKey.EmptyIgnoreRules),rules).SetTextAppearance(Resource.Style.RowText);
        foreach (var rule in list)
            Row(rules,IgnoreRule.Format(rule),ClientText.Get(rule.Kind switch {
                IgnoreRule.KindName.FileExtension => ClientKey.FileExtension, IgnoreRule.KindName.FileName => ClientKey.FileName,
                IgnoreRule.KindName.FolderName => ClientKey.RuleFolders, IgnoreRule.KindName.FileNamePrefix => ClientKey.FileNamePrefix,
                _ => throw new System.Diagnostics.UnreachableException() }),GlyphPaths.Close,ClientKey.Remove,
                () => { ignores = PairDraft.IgnoreText(list.Where(r => r != rule)); RuleRows(); Bar(); });
    }
    // A rule that cannot be read stays in its field with the reason.
    private bool AddRules(string typed)
    {
        try { ignores = PairDraft.IgnoreText(PairDraft.Ignores(ignores,typed)); }
        catch (System.IO.InvalidDataException e) { if (ignoreField != null) ignoreField.Error = e.Message; else ui.Message(e.Message); return false; }
        RuleRows(); Bar(); return true;
    }
    private void PendingRows()
    {
        if (pending == null) return;
        pending.RemoveAllViews();
        foreach (var path in saved.Rules.Shown.Select(r => r.Path).Union(folders.Staged.Keys,PathNames.Comparer)) {
            var state = folders.Displayed(path,false,saved,listings);
            var prefix = ui.GetString(Changes(path,state) ? Resource.String.editor_pending : Resource.String.editor_saved_rule);
            var button = Row(pending,path,string.Join(ui.GetString(Resource.String.row_separator),prefix,FolderChangeText.StateName(state,DeviceWords.Device)));
            button.Click+=(_,_)=>ui.Run(()=>EditFolder(path));
            button.LongClick+=(_,e)=>{e.Handled=true; HistoryMenu.Show(button,()=>((PairActivity)ui).History(saved.Id,path,true));};
        }
    }
    private async Task EditFolder(string path, bool appeared = false)
    {
        var data = await Preview(saved.Id,new FolderStateChange(path));
        var row = FolderChangeBatch.Match(data.Rows,[path],DeviceWords.Device).Single(); if (!Alive || busy || appeared && !row.Appeared) return; // A Save that began meanwhile has the draft.
        var form = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        ui.Label(ClientText.Format(ClientKey.FolderCurrent,FolderChangeText.StateName(row.Displayed,DeviceWords.Device)),form);
        var shown = folders.Displayed(path,row.Appeared,saved,listings); var selected = appeared ? FolderStateChange.Synced : shown;
        if (row.Reachable.Count == 0) return;
        var states = row.Reachable.Union([selected]).ToArray(); // A folder above can give it a state that it cannot get by itself.
        var chooser = new EditorChoice(ui,form,ui.GetString(Resource.String.folder_state),states.Select(v => FolderChangeText.StateName(v,DeviceWords.Device)).ToArray(),Array.IndexOf(states,selected));
        var settings = new LinearLayout(ui) { Orientation = Orientation.Vertical }; form.AddView(settings);
        var (a,b) = Options(path);
        void ShowOptions() => settings.Visibility = chooser.Index >= 0 && FolderChangeBatch.OffersChoices(row.Stored,states[chooser.Index]) ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Gone;
        PairQuestions.Choices(ui,settings,a,b,(w,s) => { a=w; b=s; },rejoin:true); ShowOptions(); chooser.Changed += ShowOptions;
        DetailSheet.Confirmation(ui).SetTitle(path).SetView(form).SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_,_) => {}).SetPositiveButton(Resource.String.apply_to_draft, (_,_) => ui.Run(() => {
            var target = states[chooser.Index]; bool choices = FolderChangeBatch.OffersChoices(row.Stored,target);
            if (choices) CheckChoices(a,b);
            if (target != shown) folders.Stage(path,target,row.Appeared); // The state that the draft gives already is no edit: staged again, it would replace the ticks in the folder.
            options[path] = (a,b); ShowStates();
            Render(); return Task.CompletedTask;
        })).Show();
    }
    private async Task<bool> SaveFolders()
    {
        var rows = await folders.Rows(saved,List);
        // Rows can change the draft, also to what the pair already does; then there is nothing to ask. The page can stay open, so its trees are marked again.
        ShowStates(); if (Alive) foreach (var tree in inlineTrees.Values) tree.Refresh();
        if (rows.Length == 0) return true;
        // Which folders ask for first-sync choices is known only from the host's answer; the choices do not change that answer.
        var request=FolderChangeBatch.Batch(saved.Id,rows.Select(r=>(r.Key,r.Value,(string?)null,(string?)null)),null,null);
        var preview=request with {Siblings=listings.Siblings(saved,request.Rows),ExpectedRoots=saved.Roots};
        var planned = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsExclude),preview);
        if (!await CheckFolderReply(planned)) return false;
        var data = ScreenHost.Value<FolderStates>(planned.Value);
        var matched = FolderChangeBatch.Match(data.Rows,preview.Rows,DeviceWords.Device).ToArray();
        (string,string,string?,string?) Confirmed(FolderStateOutcome r) {
            if (r.Outcome != FolderStateOutcome.SyncAgain) return (r.Path,r.State,null,null);
            var o = Options(r.Path); CheckChoices(o.Winner,o.Single);
            return (r.Path,r.State,FirstSyncChoice.DiffersValue(o.Winner),o.Single);
        }
        if (Alive) ui.Message(null, Resource.String.editor_preview_changed);
        if (await PairQuestions.Folders(ui,saved,matched,Options,(path,winner,single) => options[path] = (winner,single)) != PairQuestions.Accepted) return false;
        var batch = FolderChangeBatch.Batch(saved.Id,matched.Select(Confirmed),null,FolderChangeBatch.Outcomes(matched)) with {Siblings=data.Siblings,ExpectedRoots=saved.Roots};
        var result = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsExclude),batch);
        if (!await CheckFolderReply(result)) return false;
        saved = saved with { Rules = ScreenHost.Value<FolderStates>(result.Value).Rules }; DropFolders(); LoadRules(); return true; // The choices are used up.
    }
    private async Task<bool> CheckFolderReply(ApiResult result)
    {
        if (result.IsOk()) return true;
        if (result.Status == ApiResult.Refused && result.Reason == ApiResult.Stale) {
            InvalidateFolders(); Render();
            ui.Message(ui.GetString(Resource.String.editor_preview_changed));
        } else if (Current.Rules.Removals.FirstOrDefault(r => r.Started && result.Reason == global::SyncShark.Core.Contracts.Text.Get(TextKey.FolderStillRemoving,(TextArg.Path,r.Path))) is {} leaving) {
            await PairQuestions.StillRemoving(ui,leaving.Path);
        } else {
            ScreenHost.CheckSave(result);
            throw new WarningException(ScreenHost.Failure(result),new InvalidOperationException(result.Reason ?? result.Status)); // The page says the first, the log gets both.
        }
        return false;
    }
    private void StoreFolders(Bundle state)
    {
        var paths = folders.Staged.Keys.ToArray(); state.PutStringArray("paths",paths); foreach (var p in paths) { var row = new Bundle(); var o = Options(p); row.PutString("state",folders.Staged[p]); row.PutString("single",o.Single); row.PutInt("winner",(int)o.Winner); state.PutBundle("folder:"+p,row); }
    }
    private static (FirstRunPolicy Winner,string Single) FolderOptions(Bundle row) =>
        ((FirstRunPolicy)row.GetInt("winner",(int)FirstSyncChoice.DefaultDiffers),row.GetString("single") ?? FirstSyncChoice.DefaultOneSide);
    private void RestoreFolders(Bundle? state)
    {
        var snapshot = new Dictionary<string,string>(PathNames.Comparer);
        foreach (var p in state?.GetStringArray("paths") ?? []) {
            if (state?.GetBundle("folder:"+p) is not {} row || row.GetString("state") is not {} chosen) continue;
            snapshot.Add(p,chosen);
            options[p] = FolderOptions(row);
        }
        folders.RestoreStaged(snapshot);
    }
}
