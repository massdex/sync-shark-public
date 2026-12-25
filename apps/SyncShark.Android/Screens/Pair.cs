using Android.Content;
using Android.OS;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace SyncShark.Android.Screens;

/// <summary>Renders a new or saved pair using the shared editor's rules.</summary>
internal sealed partial class Pair(ScreenActivity ui)
{
    private PairDef saved = null!, draft = null!; // Open sets both before the page shows anything; until then a caller asks Editing or saved itself.
    private string name = "", ignores = "", baseline = "", typedRule = ""; // The rule field's own text counts as a change and is saved with the list.
    private Dictionary<string,string> accounts = [];
    private bool busy;
    private readonly PairEditorView form = new(ui);
    private EditText? nameField, ignoreField; // Each only while its tab is shown.
    private bool Fresh => PairDraft.IsUnsaved(saved);
    private bool Moving => !Fresh && PairDraft.Move(saved, draft) != null;
    private bool NeedsRoots => NoticeFilter.OffersRootChoices(saved.LastError);
    private bool Edited => Edits(folders.Staged.Count);
    private bool Edits(int ticks) => PairDraft.HasEdits(ticks, typedRule, ignores, baseline, name, saved.Name);
    internal bool Editing => saved != null && opening == null;
    internal bool CanRemove => Editing && !Fresh;
    internal string? Name => saved?.Name;
    private bool Changed => Moving || projectUnchanged || Edited;
    private bool CanSave => PairDraft.MissingFolder(draft,DeviceWords.Device) == null && (Fresh || Changed);
    private string? Invalid => PairDraft.Invalid(draft,name,FolderAccess.Exists,DeviceWords.Device);
    private bool Alive => !ui.IsDestroyed && !ui.IsFinishing && !ui.Token.IsCancellationRequested;
    internal static async Task<Dictionary<string,string>> Accounts(ScreenActivity ui) => ScreenHost.Value<AccountInfo[]>(await ui.Host.Call(ScreenHost.Method(nameof(AccountList)), new AccountList())).ToDictionary(a => a.Id, AccountName.Readable);
    private async Task<PairDef> Definition(string id) => ScreenHost.Value<PairInfo>(await ui.Host.Call(ScreenHost.Method(CommandKeys.PairsExclusions), new PairId(id, DefinitionOnly:true))).Definition;
    /// <summary>Opens a saved pair, or a new one that starts with the name, folders and account of <paramref name="template"/>.</summary>
    internal async Task Open(Bundle? state, string? id, string? appeared, string? template = null)
    {
        accounts = await Accounts(ui);
        id = state?.GetString("pair") ?? id;
        // A page that is rebuilt has an empty ID and its own fields: it no longer asks for the pair they came from.
        var now = string.IsNullOrEmpty(id) ? PairDraft.New(id == null && template != null ? await Definition(template) : null, accounts, ui.Pairs.Select(p => p.Definition.Name)).Definition : await Definition(id);
        // The page was rebuilt while a Save, a question or a sign-in was open. For a new pair the pair list settles whether it was created;
        // for a saved pair the page is first the one that was stored, and then takes what the host holds now.
        if (string.IsNullOrEmpty(id) && state?.GetBoolean("saving") == true && await Exists(now with {
            ConnectionId = state.GetString("account") ?? "", LocalRoot = state.GetString("local") ?? "", RemoteRoot = state.GetString("remote") ?? "" })) {
            if (Alive) ui.Message(ui.GetString(Resource.String.editor_interrupted));
            return;
        }
        if (!Alive) return;
        saved = now with { ConnectionId = state?.GetString("savedAccount") ?? now.ConnectionId,
            LocalRoot = state?.GetString("savedLocal") ?? now.LocalRoot, RemoteRoot = state?.GetString("savedRemote") ?? now.RemoteRoot };
        draft = saved with { ConnectionId = state?.GetString("account") ?? saved.ConnectionId };
        name = state?.GetString("name") ?? saved.Name;
        baseline = PairDraft.IgnoreText(now.Rules.Ignores); ignores = state?.GetString("ignores") ?? baseline; typedRule = state?.GetString("typedRule") ?? "";
        RestoreFolderState(state);
        bool elsewhere = !Fresh && Take(now, baseline);
        differs = (FirstRunPolicy)(state?.GetInt("differs", (int)differs) ?? (int)differs); oneSide = state?.GetString("oneSide") ?? oneSide;
        form.Section = state?.GetInt(nameof(form.Section)) ?? 0;
        Render();
        var focus = state?.GetString("focus");
        if (state != null && (focus == "name" ? nameField : focus == "ignores" ? ignoreField : null) is {} field) { field.RequestFocus(); field.SetSelection(Math.Min(state.GetInt("cursor"), field.Text!.Length)); }
        if (state != null) form.RestorePosition(state.GetInt("scroll"));
        if (elsewhere) return; // An open folder page belongs to the folders of before.
        if (appeared != null) await EditFolder(appeared, true);
        else if (state?.GetString("phonePath") is {} phonePath) {
            BrowsePhone(phonePath,state.GetBundle("folderOpening"),state.GetString("phoneQuery") ?? "");
            if (state.GetString("phoneRefusal") is {} message) ShowPhoneRefusal(message);
        }
        else if (state?.GetString("browserPath") is {} path) Browse(path, state.GetString("browserQuery") ?? "", state.GetInt("scroll"),state.GetBundle("folderOpening"));
    }
    /// <summary>The pair changed after the page read it: the page is drawn again with what the host holds now.</summary>
    private async Task ReadAgain()
    {
        var now = await Definition(saved.Id);
        if (!Alive) return;
        Take(now, PairDraft.IgnoreText(now.Rules.Ignores));
        foreach (var tree in inlineTrees.Values) tree.Stop();
        inlineTrees.Clear(); Render(); // New trees: the hits of a search are folders of before.
    }
    /// <summary>Puts the pair as it is now under the draft; true when it has other folders. A typed name and edited rules stay; ticks and a move that are not saved stay only while the pair has the same folders. <paramref name="rules"/> is its ignore list as text.</summary>
    private bool Take(PairDef now, string rules)
    {
        bool elsewhere = PairDraft.RootsChanged(saved, now);
        if (name == saved.Name) name = now.Name;
        if (ignores == baseline || ignores == rules) ignores = baseline = rules; // An edit that the pair has already is saved.
        saved = now;
        if (elsewhere) DropFolders(); else if (!Moving) draft = now;
        LoadRules(); ObserveRules(true);
        return elsewhere;
    }
    // The pair's own folders again, without a move, ticks and choices that are not saved.
    private void DropFolders() { draft = saved; projectUnchanged = false; folders.Clear(); options.Clear(); }
    private async Task<bool> Exists(PairDef pair) => (await ui.Host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),after => new PageFrom(after,DefinitionOnly:true))).Any(p => p.Definition.SameEndpoints(pair));
    internal void Store(Bundle state)
    {
        if (saved == null) return;
        state.PutInt(nameof(form.Section),form.Section);
        if (form.Scroll is {} scroll) state.PutInt("scroll",scroll.ScrollY);
        if ((nameField?.HasFocus == true ? nameField : ignoreField?.HasFocus == true ? ignoreField : null) is {} field) { state.PutString("focus",field == nameField ? "name" : "ignores"); state.PutInt("cursor",field.SelectionStart); }
        state.PutBoolean("saving", busy); state.PutString("pair", saved.Id);
        state.PutString("account", draft.ConnectionId); state.PutString("typedRule", typedRule);
        if (Fresh || name != saved.Name) state.PutString("name", name); // A name that was not typed is read again; only the page has the name of a new pair.
        if (ignores != baseline) state.PutString("ignores", ignores); // A list that was not edited is read again.
        // Android can end the app while the page is out of sight; what the page had read is then only in this bundle: https://developer.android.com/topic/libraries/architecture/saving-states
        // Without the folders that the draft was made for, a pair that has other folders since then looks like a move: the page would offer to move it back, and take the ticks for the new folders.
        state.PutString("savedAccount", saved.ConnectionId); state.PutString("savedLocal", saved.LocalRoot); state.PutString("savedRemote", saved.RemoteRoot);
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
        form.Scroll.LayoutChange += (_,_) => { foreach (var tree in inlineTrees.Values) tree.Fit(); };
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
        if (nameField?.Enabled != !Moving || !FolderSides.All(side => inlineTrees.GetValueOrDefault(side)?.Shows(Endpoint(draft,side)) == true)) { var y = form.Scroll.ScrollY; Render(); form.RestorePosition(y); return; }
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
        if(field!=null) field.Error=message; else ui.Message(message); // The end of the Save gives a refused field the focus.
    }
    private void ChooseAccount(global::Android.Views.View anchor) =>
        ChoiceMenu.Show(anchor, PairDraft.AccountOptions(accounts.Keys, accounts, draft.ConnectionId)
            .Select(x => ((string?)x.Key, x.Value)).Append((null, ClientText.Get(ClientKey.AddAccount))).ToArray(), draft.ConnectionId, id => {
                if (id == null) Start(() => Connected(Settings.Connect(ui)));
                else if (id != draft.ConnectionId) { ChangeAccount(id); Render(); }
            });
    internal async Task Connected(Task<ApiResult?> request) {
        var result=await request;if(!Alive || result==null)return;
        if(!result.IsOk()){ui.Message(ScreenHost.Failure(result));return;}
        accounts=await Accounts(ui);if(Alive)Render();
    }
    private static bool ChangedElsewhere(Exception e) => e is WarningException && e.Message == global::SyncShark.Core.Contracts.Text.Get(TextKey.PairChangedDuringRequest);
    private void Start(Func<Task> action)
    {
        if (busy) return; busy = true;
        var window = ui.Window!; window.AddFlags(global::Android.Views.WindowManagerFlags.NotTouchable);
        // The flag stops taps, not the keyboard on screen: text typed while a Save runs would be in neither what is sent nor what is stored.
        var typed = new[]{nameField,ignoreField}.OfType<EditText>().Where(f => f.Enabled).ToArray();
        foreach (var field in typed) field.Enabled = false;
        // Nor does the flag stop a hardware keyboard or a switch device: until the end nothing on the page takes the focus or is offered to them, also what is drawn meanwhile.
        var page = ui.FindViewById<FrameLayout>(Resource.Id.peer_frame)!;
        page.DescendantFocusability = global::Android.Views.DescendantFocusability.BlockDescendants;
        page.ImportantForAccessibility = global::Android.Views.ImportantForAccessibility.NoHideDescendants;
        page.ClearFocus();
        ui.Run(async () => {
            try { await action(); }
            catch (ItemFailedException e) when (e.Cause == TextKey.SettingsSaveFailed) {
                var submitted = (saved, draft, name, ignores, typedRule, form.Section);
                ui.TryAgain(() => { if (Alive && submitted == (saved, draft, name, ignores, typedRule, form.Section)) Start(action); });
            }
            catch (WarningException e) when (ChangedElsewhere(e)) { await ReadAgain(); throw; } // The host's sentence stands on the page as drawn again.
            finally {
                busy = false;
                if (Alive) {
                    window.ClearFlags(global::Android.Views.WindowManagerFlags.NotTouchable); foreach (var field in typed) field.Enabled = true;
                    page.DescendantFocusability = global::Android.Views.DescendantFocusability.BeforeDescendants;
                    page.ImportantForAccessibility = global::Android.Views.ImportantForAccessibility.Auto;
                    // A refused field shows its reason only with the focus, which it could not take before.
                    new[]{nameField,ignoreField}.FirstOrDefault(f => f?.Error != null)?.RequestFocus();
                    if (Editing) Bar();
                }
            }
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
