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
    private (FirstRunPolicy Winner,string Single) Options(string path) => options.GetValueOrDefault(path,DefaultOptions);
    private static (FirstRunPolicy Winner,string Single) DefaultOptions => (FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide);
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
    // A row of the Exclusions tab, with one action when the rules can change. Without a tap the action is shown greyed out.
    private global::Android.Views.View Row(LinearLayout card,string title,string? detail,string? sign = null,ClientKey action = default,Action? tap = null)
    {
        var row = ListRow.Create(card); ListRow.Bind(row,null,title,detail); row.SetPaddingRelative(0,0,0,0);
        row.FindViewById<TextView>(Resource.Id.row_detail)!.SetMaxLines(int.MaxValue);
        row.FindViewById(Resource.Id.row_icon)!.Visibility = global::Android.Views.ViewStates.Gone;
        if (string.IsNullOrEmpty(detail)) row.FindViewById(Resource.Id.row_detail)!.Visibility = global::Android.Views.ViewStates.Gone;
        if (sign != null && !Moving) {
            var button = PairEditorView.Sign(ui,ListRow.Trailing(row),sign,ClientText.Get(action),tap == null ? null : _=>tap());
            if (tap == null) { button.Enabled = false; button.Alpha = PairChoices.Unavailable; }
            button.ContentDescription = string.Join(ui.GetString(Resource.String.row_separator),ClientText.Get(action),title);
        }
        card.AddView(row); return row;
    }
    private void RuleRows()
    {
        if (rules == null) return;
        rules.RemoveAllViews();
        var list = IgnoreRule.ParseForEdit(ignores);
        foreach (var rule in list)
            Row(rules,IgnoreRule.Format(rule),ClientText.Get(rule.Kind switch {
                IgnoreRule.KindName.FileExtension => ClientKey.FileExtension, IgnoreRule.KindName.FileName => ClientKey.FileName,
                IgnoreRule.KindName.FolderName => ClientKey.RuleFolders, IgnoreRule.KindName.FileNamePrefix => ClientKey.FileNamePrefix,
                _ => throw new System.Diagnostics.UnreachableException() }),GlyphPaths.Close,ClientKey.Remove,
                () => { ignores = PairDraft.IgnoreText(list.Where(r => r != rule)); RuleRows(); Bar(); });
        // The rule that holds in every pair. It is only shown: it is not in the text of the rules, so no Save stores it.
        Row(rules,IgnoreRule.Format(IgnoreRule.Reserved),global::SyncShark.Core.Contracts.Text.Get(TextKey.ReservedFolderReason),GlyphPaths.Close,ClientKey.Remove);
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
        var target = appeared ? FolderStateChange.Synced : folders.Displayed(path,row.Appeared,saved,listings);
        var settings = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        void ShowOptions() => settings.Visibility = FolderChangeBatch.OffersChoices(row.Stored,target) ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Gone;
        bool chosen = appeared;
        PairChoices.FolderChoice(ui,form,row,saved,listings,folders,target,state => { target=state; chosen=true; ShowOptions(); },showPlan:true);
        form.AddView(settings);
        var (a,b) = Options(path);
        PairChoices.Choices(ui,settings,a,b,(w,s) => { a=w; b=s; },rejoin:true); ShowOptions();
        DetailSheet.Confirmation(ui).SetTitle(path).SetView(form).SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_,_) => {}).SetPositiveButton(Resource.String.apply_to_draft, (_,_) => ui.Run(() => {
            if (FolderChangeBatch.OffersChoices(row.Stored,target)) CheckChoices(a,b);
            if (chosen) folders.Choose(path,target,row.Appeared);
            options[path] = (a,b); ShowStates();
            Render(); return Task.CompletedTask;
        })).Show();
    }

    // Rows expands mixed folders in place. Keep both the editor and the ticks for the next choice unexpanded.
    private async Task<FolderStates?> PlanFolders(FolderDraft candidate,FolderListings snapshot,Task? closed = null)
    {
        bool CurrentPreview() => Alive && closed?.IsCompleted != true && snapshot == listings;
        Task<FolderChild[]> Children(string side,string address) => CurrentPreview()
            ? List(snapshot,side,address) : throw new System.OperationCanceledException();
        KeyValuePair<string,string>[] rows;
        try { rows = await candidate.Copy().Rows(saved,Children); }
        catch (System.OperationCanceledException) when (!CurrentPreview()) { return null; }
        if (!CurrentPreview()) return null;
        if (rows.Length == 0) return new FolderStates([],saved.Rules);
        var request = FolderChangeBatch.Batch(saved.Id,rows.Select(r => (r.Key,r.Value,(string?)null,(string?)null)),null,null);
        var preview = request with { Siblings=snapshot.Siblings(saved,request.Rows),ExpectedRoots=saved.Roots };
        var reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsExclude),preview);
        if (!CurrentPreview()) return null;
        if (!await CheckFolderReply(reply,editing:closed != null)) return null;
        var data = ScreenHost.Value<FolderStates>(reply.Value);
        return data with { Rows=FolderChangeBatch.Match(data.Rows,preview.Rows,DeviceWords.Device).ToArray() };
    }

    private async Task<bool> SaveFolders()
    {
        if (folders.Staged.Count == 0) return true;
        var snapshot = listings;
        var ticks = folders.Copy();
        bool Unchanged() {
            if (!Alive) return false;
            if (snapshot == listings) return true;
            ui.Message(ui.GetString(Resource.String.editor_preview_changed)); return false;
        }
        var plan = await PlanFolders(ticks,snapshot);
        if (!Unchanged() || plan == null) return false;
        var answers = plan.Rows.ToDictionary(row => row.Path,row => Options(row.Path),PathNames.Comparer);
        string? error = null;
        async Task Change(FolderStateOutcome row,string state,Task closed) {
            try {
                var next = ticks.Copy(); next.Choose(row.Path,state,row.Appeared);
                if (await PlanFolders(next,snapshot,closed) is not {} updated) { plan = null; return; }
                answers = updated.Rows.ToDictionary(r => r.Path,r => answers.GetValueOrDefault(r.Path,DefaultOptions),PathNames.Comparer);
                ticks = next; plan = updated; error = null;
            } catch (Exception e) when (!ChangedElsewhere(e) && (InlineFolderLoad.Expected(e) || e is System.IO.InvalidDataException or ArgumentException)) {
                error = LogFiles.Report(nameof(SetExclusion),e);
            }
        }
        if (plan.Rows.Count != 0) {
            ui.Message(null,Resource.String.editor_preview_changed);
            while (true) {
                var answer = await PairQuestions.Folders(ui,saved,plan.Rows,path => answers[path],
                    (path,winner,single) => answers[path]=(winner,single),(ticks,snapshot,Change),error);
                if (answer != PairQuestions.Accepted && answer != PairQuestions.Alternate) return false;
                if (!Unchanged() || plan == null) return false;
                if (answer == PairQuestions.Accepted) break;
            }
            if (plan.Rows.Count != 0 && !await SubmitFolders(plan,answers)) return false;
        }
        DropFolders(); LoadRules();
        if (form.Section == 1) PendingRows();
        foreach (var tree in inlineTrees.Values) tree.Refresh();
        return true;
    }

    private async Task<bool> SubmitFolders(FolderStates plan,Dictionary<string,(FirstRunPolicy Winner,string Single)> answers)
    {
        (string,string,string?,string?) Confirmed(FolderStateOutcome r) {
            if (r.Outcome != FolderStateOutcome.SyncAgain) return (r.Path,r.State,null,null);
            var o = answers[r.Path]; CheckChoices(o.Winner,o.Single);
            return (r.Path,r.State,FirstSyncChoice.DiffersValue(o.Winner),o.Single);
        }
        var batch = FolderChangeBatch.Batch(saved.Id,plan.Rows.Select(Confirmed),null,FolderChangeBatch.Outcomes(plan.Rows)) with { Siblings=plan.Siblings,ExpectedRoots=saved.Roots };
        var result = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsExclude),batch);
        if (!Alive || !await CheckFolderReply(result)) return false;
        saved = saved with { Rules = ScreenHost.Value<FolderStates>(result.Value).Rules };
        return true;
    }
    private async Task<bool> CheckFolderReply(ApiResult result,bool editing = false)
    {
        if (result.IsOk()) return true;
        if (result.Status == ApiResult.Stale || result.Status == ApiResult.Refused && result.Reason == ApiResult.Stale) {
            InvalidateFolders(); Render();
            ui.Message(ui.GetString(Resource.String.editor_preview_changed));
        } else if (!editing && Current.Rules.Removals.FirstOrDefault(r => r.Started && result.Reason == global::SyncShark.Core.Contracts.Text.Get(TextKey.FolderStillRemoving,(TextArg.Path,r.Path))) is {} leaving) {
            await PairQuestions.StillRemoving(ui,leaving.Path);
        } else {
            if (!editing) ScreenHost.CheckSave(result);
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
