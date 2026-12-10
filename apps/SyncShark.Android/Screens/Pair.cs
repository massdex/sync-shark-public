using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Renders a new or saved pair using the shared editor's rules.</summary>
internal sealed partial class Pair(ScreenActivity ui)
{
    private PairDef saved, draft;
    private string name, ignores, baseline;
    private Dictionary<string,string> accounts;
    private bool busy;
    private readonly PairEditorView form = new(ui);
    private EditText nameField, ignoreField;
    private string Device => ui.GetString(Resource.String.editor_phone);
    private string Bin => ui.GetString(Resource.String.editor_bin);
    private bool Fresh => PairDraft.IsUnsaved(saved);
    private bool Moving => !Fresh && PairDraft.Move(saved, draft) != null;
    private bool NeedsRoots => saved.LastError == nameof(TextKey.FailRootChanged);
    private bool Edited => PairDraft.HasEdits(folders.Staged.Count, "", ignores, baseline, name, saved.Name);
    internal bool CanRemove => saved != null && !Fresh && browser == null;
    private bool Alive => !ui.IsDestroyed && !ui.IsFinishing && !ui.Token.IsCancellationRequested;
    internal async Task Open(Bundle state, string id, string appeared)
    {
        accounts = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call("account.list", new AccountList())).ToDictionary(a => a.Id, AccountName.Readable);
        id = state?.GetString("pair") ?? id;
        var pair = string.IsNullOrEmpty(id) ? PairDraft.New(null, accounts) : ScreenHost.Value<PairInfo>(await ui.Host.Call("pair.get", new PairId(id)));
        if (!Alive) return;
        saved = pair.Definition;
        ObserveRules();
        draft = saved with { LocalRoot = state?.GetString("local") ?? saved.LocalRoot, RemoteRoot = state?.GetString("remote") ?? saved.RemoteRoot, ConnectionId = state?.GetString("account") ?? saved.ConnectionId };
        name = state?.GetString("name") ?? saved.Name;
        baseline = PairDraft.IgnoreText(saved.Rules.Ignores); ignores = state?.GetString("ignores") ?? baseline;
        var index = FolderDraft.Index(saved.Rules.Exclusions); folders.Load(index.States, index.Below);
        RestoreFolders(state); RestoreSelection(state); projectUnchanged=state?.GetBoolean("scopeChanged")==true;
        differs = (FirstRunPolicy)(state?.GetInt("differs", (int)differs) ?? (int)differs); oneSide = state?.GetString("oneSide") ?? oneSide;
        form.Section = state?.GetInt(nameof(form.Section)) ?? 0;
        Render();
        var focus = state?.GetString("focus");
        if ((focus == "name" ? nameField : focus == "ignores" ? ignoreField : null) is {} field) { field.RequestFocus(); field.SetSelection(Math.Min(state.GetInt("cursor"), field.Text.Length)); }
        if (state != null) form.RestorePosition(state.GetInt("scroll"));
        if (appeared != null) await EditFolder(appeared, true);
        else if (state?.GetString("browserPath") is {} path) Browse(path, state.GetString("browserQuery"), state.GetInt("scroll"));
    }
    internal void Store(Bundle state)
    {
        if (saved == null) return;
        state.PutInt(nameof(form.Section),form.Section);
        if (form.Scroll is {} scroll) state.PutInt("scroll",scroll.ScrollY);
        if ((nameField?.HasFocus == true ? nameField : ignoreField?.HasFocus == true ? ignoreField : null) is {} field) { state.PutString("focus",field == nameField ? "name" : "ignores"); state.PutInt("cursor",field.SelectionStart); }
        state.PutBoolean("scopeChanged",projectUnchanged); state.PutBoolean("saving", busy); state.PutString("pair", saved.Id); state.PutString("local", draft.LocalRoot); state.PutString("remote", draft.RemoteRoot);
        state.PutString("account", draft.ConnectionId); state.PutString("name", name); state.PutString("ignores", ignores);
        state.PutInt("differs", (int)differs); state.PutString("oneSide", oneSide); StoreFolders(state); browser?.Store(state);
        foreach(var side in new[]{OptionKeys.LocalValue,SetExclusion.Remote}) { var picks=selection.Picks(side);state.PutStringArray(side+".picks",picks.Where(p=>p.Value).Select(p=>p.Key).ToArray());state.PutStringArray(side+".holes",picks.Where(p=>!p.Value).Select(p=>p.Key).ToArray()); }
    }
    private void Render()
    {
        browser?.Detach(); browser = null;
        form.Show(Fresh ? ClientText.Get(ClientKey.AddPair) : saved.Name, Fresh || Moving || NeedsRoots,
            RenderSection, () => Start(SaveAndClose), Leave);
        ui.InvalidateOptionsMenu();
    }
    private void RenderSection()
    {
        nameField = ignoreField = null;
        if (form.Section == 0) RenderFolders();
        else if (form.Section == 1) RenderExclusions();
        else {
            if (ShowFirstSyncChoices(saved, NeedsRoots || Moving)) FirstSyncFields();
            if (!Fresh && !Moving && NeedsRoots) {
                form.Button(ClientText.Get(ClientKey.ConfirmKeepRoots), () => Start(() => AcceptExisting(true)));
                form.Button(ClientText.Get(ClientKey.ConfirmResetRoots), () => Start(() => AcceptExisting(false)));
            }
        }
    }
    internal static bool ShowFirstSyncChoices(PairDef pair, bool needsRoots) => !pair.Rules.FirstSynced || needsRoots;
    private void FirstSyncFields()
    {
        ui.Label(ui.GetString(Resource.String.editor_first_sync),form.Fields);
        ui.Label(ui.GetString(Resource.String.editor_first_help),form.Fields);
        ChoiceFields(form.Fields, differs, oneSide, (a,b) => { differs=a; oneSide=b; });
    }
    private void RenderFolders()
    {
        global::Android.Views.View account = null, remote = null;
        void Locks() {
            bool editable = PairDraft.AccountEditable(saved,Edited);
            if (account != null) { account.Enabled = editable; account.TooltipText = PairDraft.AccountTip(saved,editable); }
            if (remote != null) remote.Enabled = PairDraft.AccountEditable(saved,Edited) && draft.ConnectionId.Length != 0;
        }
        nameField = form.Field(ui.GetString(Resource.String.pair_name),name,true,!Moving,s=>{ name=s; Locks(); });
        if (PairDraft.AccountEditable(saved,Edited)) form.Row(ui.GetString(Resource.String.choose_phone_folder),draft.LocalRoot,()=>
            PhoneFolderPicker.Pick(ui,path=>{PickRoot(OptionKeys.LocalValue,path); Render();},draft.LocalRoot));
        else ui.Label(string.Format(ui.GetString(Resource.String.editor_label_value),ui.GetString(Resource.String.editor_phone_folder),draft.LocalRoot),form.Fields);
        account = form.Row(ClientText.Get(ClientKey.Account),AccountName.Label(accounts,draft.ConnectionId),ChooseAccount,folder:false);
        if (PairDraft.AccountEditable(saved,Edited)) form.Button(ui.GetString(Resource.String.connect_dropbox_account),()=>Start(Connect));
        if (accounts.Count == 0) ui.Label(ui.GetString(Resource.String.connect_a_dropbox_account_in_settings_first),form.Fields);
        remote = form.Row(ui.GetString(RootAction(saved,draft)),draft.RemoteRoot,()=>Browse(draft.RemoteRoot));
        if (!Fresh && Edited) ui.Label(ClientText.Get(ClientKey.SaveOrDiscardFirst),form.Fields);
        ShowExplorer();
        Locks();
    }
    internal static int RootAction(PairDef saved,PairDef draft) =>
        draft.RemoteRoot.Length == 0 ? Resource.String.editor_choose_dropbox : Resource.String.editor_change_dropbox;
    private void ShowError(int section,string message,bool ignore=false,bool invalidName=false)
    {
        form.Section=section; Render();
        var field=ignore?ignoreField:invalidName?nameField:null;
        if(field!=null) { field.Error=message; field.RequestFocus(); } else ui.Message(message);
    }
    private async Task Connect()
    {
        var connected = ScreenHost.Value<AccountId>(await ui.Host.Call("account.connect",new Empty()));
        accounts = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call("account.list",new AccountList())).ToDictionary(a => a.Id,AccountName.Readable);
        if (!Alive) return;
        if (PairDraft.AccountEditable(saved,Edited) && accounts.ContainsKey(connected.Id) && connected.Id != draft.ConnectionId) ChangeAccount(connected.Id);
        Render();
    }
    private void ChooseAccount()
    {
        var options = PairDraft.AccountOptions(accounts.Keys.Append(draft.ConnectionId).Where(s => s.Length != 0).Distinct(), accounts, draft.ConnectionId).ToArray();
        new Google.Android.Material.Dialog.MaterialAlertDialogBuilder(ui).SetTitle(ClientText.Get("Account")).SetItems(options.Select(x => x.Value).ToArray(), (_,e) => {
            var id = options[e.Which].Key; if (id == draft.ConnectionId) return; ChangeAccount(id); Render();
        }).SetNegativeButton(Resource.String.cancel, (_,_) => {}).Show();
    }
    private void Start(Func<Task> action)
    {
        if (busy) return; busy = true;
        ui.Window.AddFlags(global::Android.Views.WindowManagerFlags.NotTouchable);
        ui.Run(async () => { try { await action(); } finally { busy = false; if (Alive) ui.Window.ClearFlags(global::Android.Views.WindowManagerFlags.NotTouchable); } });
    }
    internal void Leave()
    {
        if (browser != null) browser.Back();
        else Leave(ui.Finish);
    }
    internal void Leave(Action destination)
    {
        if (busy) return;
        if (saved == null || !(Fresh || Moving || projectUnchanged || Edited)) { destination(); return; }
        new Google.Android.Material.Dialog.MaterialAlertDialogBuilder(ui).SetMessage(ClientText.Get("SaveRulesPrompt")).SetPositiveButton(Resource.String.save, (_,_) => Start(async () => { if (await Save() && Alive) destination(); }))
            .SetNegativeButton(ClientText.Get("DiscardRules"), (_,_) => destination()).SetNeutralButton(Resource.String.cancel, (_,_) => {}).Show();
    }
}
