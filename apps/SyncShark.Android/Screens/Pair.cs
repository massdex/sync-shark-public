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
    private EditText nameField, ignoreField;
    private string Device => ui.GetString(Resource.String.editor_phone);
    private string Bin => ui.GetString(Resource.String.editor_bin);
    private bool Fresh => PairDraft.IsUnsaved(saved);
    private bool Moving => !Fresh && PairDraft.Move(saved, draft) != null;
    private bool NeedsRoots => saved.LastError == nameof(TextKey.FailRootChanged);
    private bool Edited => PairDraft.HasEdits(folders.Staged.Count, "", ignores, baseline, name, saved.Name);
    internal bool CanRemove => saved != null && !Fresh;
    private bool Alive => !ui.IsDestroyed && !ui.IsFinishing && !ui.Token.IsCancellationRequested;
    internal async Task Open(Bundle state, string id, string appeared)
    {
        accounts = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call("account.list", new AccountList())).ToDictionary(a => a.Id, AccountName.Readable);
        id = state?.GetString("pair") ?? id;
        var pair = string.IsNullOrEmpty(id) ? PairDraft.New(null, accounts) : ScreenHost.Value<PairInfo>(await ui.Host.Call("pair.get", new PairId(id)));
        if (!Alive) return;
        saved = pair.Definition;
        draft = saved with { LocalRoot = state?.GetString("local") ?? saved.LocalRoot, RemoteRoot = state?.GetString("remote") ?? saved.RemoteRoot, ConnectionId = state?.GetString("account") ?? saved.ConnectionId };
        name = state?.GetString("name") ?? saved.Name;
        baseline = PairDraft.IgnoreText(saved.Rules.Ignores); ignores = state?.GetString("ignores") ?? baseline;
        var index = FolderDraft.Index(saved.Rules.Exclusions); folders.Load(index.States, index.Below);
        RestoreFolders(state);
        differs = (FirstRunPolicy)(state?.GetInt("differs", (int)differs) ?? (int)differs); oneSide = state?.GetString("oneSide") ?? oneSide;
        Render();
        var focus = state?.GetString("focus");
        if ((focus == "name" ? nameField : focus == "ignores" ? ignoreField : null) is {} field) { field.RequestFocus(); field.SetSelection(Math.Min(state.GetInt("cursor"), field.Text.Length)); }
        if (ui.Page.Parent is ScrollView scroll && state != null) scroll.Post(() => scroll.ScrollTo(0,state.GetInt("scroll")));
        if (appeared != null) await EditFolder(appeared, true);
        else if (state?.GetString("browserSide") is {} side) Browse(side, state.GetString("browserPath"), state.GetString("browserQuery"));
    }
    internal void Store(Bundle state)
    {
        if (saved == null) return;
        if (ui.Page?.Parent is ScrollView scroll) state.PutInt("scroll",scroll.ScrollY);
        if ((nameField?.HasFocus == true ? nameField : ignoreField?.HasFocus == true ? ignoreField : null) is {} field) { state.PutString("focus",field == nameField ? "name" : "ignores"); state.PutInt("cursor",field.SelectionStart); }
        state.PutBoolean("saving", busy); state.PutString("pair", saved.Id); state.PutString("local", draft.LocalRoot); state.PutString("remote", draft.RemoteRoot);
        state.PutString("account", draft.ConnectionId); state.PutString("name", name); state.PutString("ignores", ignores);
        state.PutInt("differs", (int)differs); state.PutString("oneSide", oneSide); StoreFolders(state); browser?.Store(state);
    }
    private EditText Field(string label, string value, Action<string> change, bool single)
    {
        ui.Label(label); var field = new EditText(ui) { Text = value, ContentDescription = label, Enabled = !Moving };
        field.SetSingleLine(single); field.TextChanged += (_, _) => change(field.Text); ui.Page.AddView(field); return field;
    }
    private void Render()
    {
        ui.StartPage(Fresh ? ClientText.Get("AddPair") : saved.Name); ui.InvalidateOptionsMenu();
        Button account = null;
        void AccountLock() { if (account != null) { account.Enabled = PairDraft.AccountEditable(saved, Edited); account.ContentDescription = PairDraft.AccountTip(saved, account.Enabled); } }
        nameField = Field(ui.GetString(Resource.String.pair_name), name, s => { name = s; AccountLock(); }, true);
        ui.Label(ClientText.Get("FolderTab")); ui.Label(draft.LocalRoot);
        ui.Button(ui.GetString(Fresh ? Resource.String.choose_phone_folder : Resource.String.browse_phone_folders), () => {
            if (Fresh) FolderAccess.Pick(ui, path => { draft = draft with { LocalRoot = path }; Render(); }); else Browse(OptionKeys.LocalValue);
        }).Enabled = !Moving;
        account = ui.Button(ClientText.Get("Account") + ": " + AccountName.Label(accounts, draft.ConnectionId), ChooseAccount); AccountLock();
        if (PairDraft.AccountEditable(saved,Edited)) ui.Button(ui.GetString(Resource.String.connect_dropbox_account), () => Start(Connect));
        if (accounts.Count == 0) ui.Label(ui.GetString(Resource.String.connect_a_dropbox_account_in_settings_first));
        ui.Label(draft.RemoteRoot); ui.Button(ui.GetString(Resource.String.browse_dropbox_folders), () => Browse(Fresh || Moving ? "" : SetExclusion.Remote)).Enabled = draft.ConnectionId.Length != 0;
        ui.Label(ClientText.Get("Exclusions")); ignoreField = Field(ClientText.Get("RulesLabel"), ignores, s => { ignores = s; AccountLock(); }, false);
        if (!Moving) FolderRows();
        if (Fresh || Moving || NeedsRoots) { ui.Label(ClientText.Get("SettingsPage")); ChoiceFields(ui.Page, differs, oneSide, (a,b) => { differs = a; oneSide = b; }); }
        if (!Fresh && !Moving && NeedsRoots) {
            ui.Button(ClientText.Get("ConfirmKeepRoots"), () => Start(() => AcceptExisting(true)));
            ui.Button(ClientText.Get("ConfirmResetRoots"), () => Start(() => AcceptExisting(false)));
        }
        ui.Button(ui.GetString(Resource.String.save), () => Start(SaveAndClose)); ui.Button(ClientText.Get("DiscardRules"), Leave);
    }
    private async Task Connect()
    {
        var connected = ScreenHost.Value<AccountId>(await ui.Host.Call("account.connect",new Empty()));
        accounts = ScreenHost.Value<AccountInfo[]>(await ui.Host.Call("account.list",new AccountList())).ToDictionary(a => a.Id,AccountName.Readable);
        if (!Alive) return;
        if (PairDraft.AccountEditable(saved,Edited) && accounts.ContainsKey(connected.Id) && connected.Id != draft.ConnectionId) draft = PairDraft.WithAccount(draft,connected.Id);
        Render();
    }
    private void ChooseAccount()
    {
        var options = PairDraft.AccountOptions(accounts.Keys.Append(draft.ConnectionId).Where(s => s.Length != 0).Distinct(), accounts, draft.ConnectionId).ToArray();
        new AlertDialog.Builder(ui).SetTitle(ClientText.Get("Account")).SetItems(options.Select(x => x.Value).ToArray(), (_,e) => {
            var id = options[e.Which].Key; if (id == draft.ConnectionId) return; draft = PairDraft.WithAccount(draft,id); Render();
        }).SetNegativeButton(Resource.String.cancel, (_,_) => {}).Show();
    }
    private void Start(Func<Task> action)
    {
        if (busy) return; busy = true;
        ui.Window.AddFlags(global::Android.Views.WindowManagerFlags.NotTouchable);
        ui.Run(async () => { try { await action(); } finally { busy = false; if (Alive) ui.Window.ClearFlags(global::Android.Views.WindowManagerFlags.NotTouchable); } });
    }
    internal void Leave() => Leave(ui.Finish);
    internal void Leave(Action destination)
    {
        if (busy) return;
        if (saved == null || !(Fresh || Moving || Edited)) { destination(); return; }
        new AlertDialog.Builder(ui).SetMessage(ClientText.Get("SaveRulesPrompt")).SetPositiveButton(Resource.String.save, (_,_) => Start(async () => { if (await Save() && Alive) destination(); }))
            .SetNegativeButton(ClientText.Get("DiscardRules"), (_,_) => destination()).SetNeutralButton(Resource.String.cancel, (_,_) => {}).Show();
    }
}
