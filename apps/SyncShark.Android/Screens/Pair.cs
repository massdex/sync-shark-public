using Android.Content;
using Android.OS;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SyncShark.Android.Screens;

/// <summary>Renders a new or saved pair using the shared editor's rules.</summary>
internal sealed partial class Pair(ScreenActivity ui)
{
    private PairDef saved, draft;
    private string name, ignores, baseline, typedRule = ""; // The rule field's own text counts as a change and is saved with the list.
    private Dictionary<string,string> accounts;
    private bool busy;
    private readonly PairEditorView form = new(ui);
    private EditText nameField, ignoreField;
    private bool Fresh => PairDraft.IsUnsaved(saved);
    private bool Moving => !Fresh && PairDraft.Move(saved, draft) != null;
    private bool NeedsRoots => NoticeFilter.OffersRootChoices(saved.LastError);
    private bool Edited => PairDraft.HasEdits(folders.Staged.Count, typedRule, ignores, baseline, name, saved.Name);
    internal bool Editing => saved != null && opening == null;
    internal bool CanRemove => Editing && !Fresh;
    internal string Name => saved?.Name;
    private bool Changed => Moving || projectUnchanged || Edited;
    private bool CanSave => PairDraft.MissingFolder(draft,DeviceWords.Device) == null && (Fresh || Changed);
    private bool Alive => !ui.IsDestroyed && !ui.IsFinishing && !ui.Token.IsCancellationRequested;
    internal static async Task<Dictionary<string,string>> Accounts(ScreenActivity ui) => ScreenHost.Value<AccountInfo[]>(await ui.Host.Call(ScreenHost.Method(nameof(AccountList)), new AccountList())).ToDictionary(a => a.Id, AccountName.Readable);
    internal async Task Open(Bundle state, string id, string appeared)
    {
        accounts = await Accounts(ui);
        id = state?.GetString("pair") ?? id;
        var pair = string.IsNullOrEmpty(id) ? PairDraft.New(null, accounts, ui.Pairs.Select(p => p.Definition.Name)) : ScreenHost.Value<PairInfo>(await ui.Host.Call(ScreenHost.Method(CommandKeys.PairsExclusions), new PairId(id)));
        // The page was rebuilt while a Save, a question or a sign-in was open. For a new pair the pair list settles whether it was created;
        // for a saved pair the draft lies over what the host holds now.
        if (string.IsNullOrEmpty(id) && state?.GetBoolean("saving") == true && await Exists(pair.Definition with {
            ConnectionId = state.GetString("account"), LocalRoot = state.GetString("local"), RemoteRoot = state.GetString("remote") })) {
            if (Alive) ui.Message(ui.GetString(Resource.String.editor_interrupted));
            return;
        }
        if (!Alive) return;
        saved = pair.Definition;
        ObserveRules();
        draft = saved with { ConnectionId = state?.GetString("account") ?? saved.ConnectionId };
        name = state?.GetString("name") ?? saved.Name;
        baseline = PairDraft.IgnoreText(saved.Rules.Ignores); ignores = state?.GetString("ignores") ?? baseline; typedRule = state?.GetString("typedRule") ?? "";
        LoadRules();
        RestoreFolderState(state);
        differs = (FirstRunPolicy)(state?.GetInt("differs", (int)differs) ?? (int)differs); oneSide = state?.GetString("oneSide") ?? oneSide;
        form.Section = state?.GetInt(nameof(form.Section)) ?? 0;
        Render();
        var focus = state?.GetString("focus");
        if ((focus == "name" ? nameField : focus == "ignores" ? ignoreField : null) is {} field) { field.RequestFocus(); field.SetSelection(Math.Min(state.GetInt("cursor"), field.Text.Length)); }
        if (state != null) form.RestorePosition(state.GetInt("scroll"));
        if (appeared != null) await EditFolder(appeared, true);
        else if (state?.GetString("phonePath") is {} phonePath) {
            BrowsePhone(phonePath,state.GetBundle("folderOpening"),state.GetString("phoneQuery"));
            if (state.GetString("phoneRefusal") is {} message) ShowPhoneRefusal(message);
        }
        else if (state?.GetString("browserPath") is {} path) Browse(path, state.GetString("browserQuery"), state.GetInt("scroll"),state.GetBundle("folderOpening"));
    }
    private async Task<bool> Exists(PairDef pair) => (await ui.Host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),after => new PageFrom(after,DefinitionOnly:true))).Any(p => p.Definition.SameEndpoints(pair));
    internal void Store(Bundle state)
    {
        if (saved == null) return;
        state.PutInt(nameof(form.Section),form.Section);
        if (form.Scroll is {} scroll) state.PutInt("scroll",scroll.ScrollY);
        if ((nameField?.HasFocus == true ? nameField : ignoreField?.HasFocus == true ? ignoreField : null) is {} field) { state.PutString("focus",field == nameField ? "name" : "ignores"); state.PutInt("cursor",field.SelectionStart); }
        state.PutBoolean("saving", busy); state.PutString("pair", saved.Id);
        state.PutString("account", draft.ConnectionId); state.PutString("name", name); state.PutString("ignores", ignores); state.PutString("typedRule", typedRule);
        state.PutInt("differs", (int)differs); state.PutString("oneSide", oneSide); StoreFolderState(state);
        browser?.Store(state); phone?.Store(state);
        if (opening != null) state.PutBundle("folderOpening",opening);
    }
    private void Render()
    {
        browser?.Detach(); browser = null;
        var typing = ui.CurrentFocus as EditText;
        form.Show(Fresh ? ClientText.Get(ClientKey.AddPair) : ui.GetString(Resource.String.editor_edit_pair), OffersFirstSync,
            RenderSection);
        Bar();
        // A field that came through the redraw takes the keyboard again once the new page has it.
        if (typing != null) form.Scroll.Post(() => { if (typing.IsAttachedToWindow) typing.RequestFocus(); });
        ui.InvalidateOptionsMenu();
    }
    // The main action is grey while it cannot work, and says that something is not saved while it can.
    private void Bar()
    {
        bool can = CanSave;
        var main = (ClientText.Get(Fresh ? ClientKey.CreatePair : ClientKey.Save),(Action)(() => Start(SaveAndClose)),true,can);
        if (can) ui.Actions((ClientText.Get(ClientKey.NotSavedYet),null,false,false),main); else ui.Actions(main);
    }
    /// <summary>After a tick in a tree: the views on screen take the draft as it is now, so an open search or name field is not touched.</summary>
    private void ShowTicks()
    {
        // The name is locked while the pair's folders change. That change can also add or drop the Settings tab, and a card shows another folder: only a new page can do that.
        if (nameField.Enabled == Moving || !FolderSides.All(side => inlineTrees.GetValueOrDefault(side)?.Shows(Endpoint(draft,side)) == true)) { var y = form.Scroll.ScrollY; Render(); form.RestorePosition(y); return; }
        ui.Message(null); Locks(); Bar();
        foreach (var tree in inlineTrees.Values) tree.Refresh();
    }
    private void RenderSection()
    {
        nameField = ignoreField = null;
        if (form.Section == 0) RenderFolders();
        else if (form.Section == 1) RenderExclusions();
        else {
            if (OffersFirstSync) FirstSyncFields();
            if (!Fresh && !Moving && NeedsRoots) {
                form.Button(ClientText.Get(ClientKey.ConfirmKeepRoots), () => Start(() => AcceptExisting(true)));
                form.Button(ClientText.Get(ClientKey.ConfirmResetRoots), () => Start(() => AcceptExisting(false)));
            }
        }
    }
    private bool OffersFirstSync => ShowFirstSyncChoices(saved, Moving || NeedsRoots);
    internal static bool ShowFirstSyncChoices(PairDef pair, bool needsRoots) => !pair.Rules.FirstSynced || needsRoots;
    private void FirstSyncFields()
    {
        var card = form.Card(ui.GetString(Resource.String.editor_first_sync));
        ui.Label(ui.GetString(Resource.String.editor_first_help),card).SetTextAppearance(Resource.Style.RowText);
        PairQuestions.Choices(ui, card, differs, oneSide, (a,b) => { differs=a; oneSide=b; });
    }
    private void RenderFolders()
    {
        nameField = form.Field(ClientText.Get(ClientKey.PairName),name,true,!Moving,s=>{ name=s; Locks(); Bar(); });
        foreach (var side in FolderSides) Explorer(side,Endpoint(draft,side));
        Locks();
    }
    // The account and both folders wait until other changes are saved or discarded.
    private void Locks() { bool editable = PairDraft.AccountEditable(saved,Edited); foreach (var tree in inlineTrees.Values) tree.Lock(editable); }
    private void ShowError(int section,string message,bool ignore=false,bool invalidName=false)
    {
        form.Section=section; Render();
        var field=ignore?ignoreField:invalidName?nameField:null;
        if(field!=null) { field.Error=message; field.RequestFocus(); } else ui.Message(message);
    }
    private void ChooseAccount(global::Android.Views.View anchor) =>
        ChoiceMenu.Show(anchor, PairDraft.AccountOptions(accounts.Keys, accounts, draft.ConnectionId)
            .Select(x => (x.Key, x.Value)).Append(((string)null, ClientText.Get(ClientKey.AddAccount))).ToArray(), draft.ConnectionId, id => {
                if (id == null) Start(() => Connected(Settings.Connect(ui)));
                else if (id != draft.ConnectionId) { ChangeAccount(id); Render(); }
            });
    internal async Task Connected(Task<ApiResult> request) {
        var result=await request;if(!Alive || result==null)return;
        if(!result.IsOk()){ui.Message(ScreenHost.Failure(result));return;}
        accounts=await Accounts(ui);if(Alive)Render();
    }
    private void Start(Func<Task> action)
    {
        if (busy) return; busy = true;
        ui.Window.AddFlags(global::Android.Views.WindowManagerFlags.NotTouchable);
        // The flag stops taps, not the keyboard on screen: text typed while a Save runs would be in neither what is sent nor what is stored.
        var typed = new[]{nameField,ignoreField}.Where(f => f?.Enabled == true).ToArray();
        foreach (var field in typed) field.Enabled = false;
        ui.Run(async () => {
            try { await action(); }
            catch (ItemFailedException e) when (e.Cause == TextKey.SettingsSaveFailed) {
                var submitted = (saved, draft, name, ignores, typedRule, form.Section);
                ui.TryAgain(() => { if (Alive && submitted == (saved, draft, name, ignores, typedRule, form.Section)) Start(action); });
            }
            finally { busy = false; if (Alive) { ui.Window.ClearFlags(global::Android.Views.WindowManagerFlags.NotTouchable); foreach (var field in typed) field.Enabled = true; if (Editing) Bar(); } }
        });
    }
    internal void Leave() => Leave(ui.Finish);
    internal void Leave(Action destination)
    {
        if (busy) return;
        if (browser != null) { browser.Back(); return; }
        if (phone != null) { phone.Back(); return; }
        if (saved == null || !(Fresh || Changed)) { destination(); return; }
        ui.Run(async () => {
            if (Fresh && !CanSave) { if (await PairQuestions.DiscardNew(ui) == PairQuestions.Accepted) destination(); return; }
            var answer = await PairQuestions.Unsaved(ui,Unsaved());
            if (answer == PairQuestions.Accepted) Start(async () => { if (await Save() && Alive) destination(); });
            else if (answer == PairQuestions.Alternate) destination();
        });
    }
    // One folder that leaves Dropbox is named; the question of the Save shows every change.
    private string Unsaved() => folders.Staged.Count == 1 && folders.Staged.Single() is { Value: FolderStateChange.PcOnly, Key: var path }
        ? ClientText.Format(ClientKey.LeaveRemoves,ClientText.Format(ClientKey.FolderRemoveAny,PathNames.Name(path))) : ClientText.Get(ClientKey.SaveRulesPrompt);
}
