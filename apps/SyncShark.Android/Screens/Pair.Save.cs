using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private FirstRunPolicy differs = FirstSyncChoice.DefaultDiffers;
    private string oneSide = FirstSyncChoice.DefaultOneSide;
    private void ChoiceFields(LinearLayout form, FirstRunPolicy initial, string single, Action<FirstRunPolicy,string> changed)
    {
        var a = Spinner(form, ui.GetString(Resource.String.when_files_differ), FirstSyncChoice.Differs.Select(v => FirstSyncChoice.DiffersText(v, Device)).ToArray(), FirstSyncChoice.Differs.ToList().IndexOf(initial));
        var b = Spinner(form, ui.GetString(Resource.String.files_on_one_side), FirstSyncChoice.OneSide.Select(FirstSyncChoice.OneSideText).ToArray(), FirstSyncChoice.OneSide.ToList().IndexOf(single));
        void Update() { if (a.SelectedItemPosition >= 0 && b.SelectedItemPosition >= 0) changed(FirstSyncChoice.Differs[a.SelectedItemPosition], FirstSyncChoice.OneSide[b.SelectedItemPosition]); }
        a.ItemSelected += (_,_) => Update(); b.ItemSelected += (_,_) => Update();
    }
    private Spinner Spinner(LinearLayout form, string label, string[] values, int selected)
    {
        ui.Label(label, form); var spinner = new Spinner(ui) { ContentDescription = label };
        var adapter = new ArrayAdapter<string>(ui, global::Android.Resource.Layout.SimpleSpinnerItem, values);
        adapter.SetDropDownViewResource(global::Android.Resource.Layout.SimpleSpinnerDropDownItem);
        spinner.Adapter = adapter; if (selected >= 0) spinner.SetSelection(selected); form.AddView(spinner); return spinner;
    }
    private string Effect(FirstRunPolicy winner, string single)
    {
        if (FirstSyncRange.Refusal(winner, single == FolderStateChange.Match ? OneSidePolicy.MatchExactly : single == FolderStateChange.Keep ? OneSidePolicy.KeepEverything : OneSidePolicy.RespectDeletes) is {} refusal) throw new WarningException(refusal);
        return FirstSyncChoice.Effect(winner,single,Device,Bin);
    }
    private async Task<int> Confirm(string title, string message, string positive, string alternate = null)
    {
        if (!Alive) return 0;
        var answer = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = new AlertDialog.Builder(ui).SetTitle(title).SetMessage(message).SetPositiveButton(positive, (_,_) => answer.TrySetResult(1)).SetNegativeButton(Resource.String.cancel, (_,_) => answer.TrySetResult(0));
        if (alternate != null) builder.SetNeutralButton(alternate, (_,_) => answer.TrySetResult(2));
        var dialog = builder.Create(); dialog.DismissEvent += (_,_) => answer.TrySetResult(0); dialog.Show();
        using var cancellation = ui.Token.Register(() => answer.TrySetCanceled()); return await answer.Task;
    }
    private string Roots => string.Join("\n", name, draft.LocalRoot, draft.RemoteRoot, AccountName.Label(accounts,draft.ConnectionId));
    private async Task SaveAndClose() { if (await Save() && Alive) ui.Finish(); }
    private async Task<bool> Save()
    {
        try { return await PairDraft.Save(Fresh, Moving, () => RootsSave(true), () => RootsSave(false), SaveFolders, SaveName, SaveIgnores); }
        catch (InvalidDataException e) { ui.Message(e.Message); return false; }
    }
    private async Task<bool> RootsSave(bool create)
    {
        var title = create ? ClientText.Get("CreatePair") : ClientText.Get("ConfirmResetRoots");
        if (PairDraft.MissingFolder(draft,Device) is {} missing) throw new WarningException(missing);
        bool Available(string path) { FolderAccess.RequireAvailable(path); return Directory.Exists(path); }
        if (create && PairDraft.Invalid(draft,name,Available,Device) is {} invalid) throw new WarningException(invalid);
        var rules = PairDraft.Ignores(ignores, ""); var a = FirstSyncChoice.DiffersValue(differs); var b = oneSide;
        if (await Confirm(title,string.Join("\n", Roots,FirstSyncChoice.DiffersText(differs,Device),FirstSyncChoice.OneSideText(b),Effect(differs,b)),title) != 1) return false;
        var value = create ? await ui.Host.Call("pair.add",new AddPair(name,draft.LocalRoot,draft.RemoteRoot,draft.ConnectionId,a,b,rules)) : await ui.Host.Call("pair.acceptRoots",new AcceptRoots(saved.Id,OptionKeys.FirstSyncValue,a,b,draft.ConnectionId,draft.RemoteRoot));
        saved = draft = ScreenHost.Value<PairDef>(value); name = saved.Name; baseline = ignores = PairDraft.IgnoreText(saved.Rules.Ignores);
        return true;
    }
    private async Task AcceptExisting(bool keep)
    {
        if (Edited) { ui.Message(ClientText.Get("SaveOrDiscardFirst")); return; }
        string title = ClientText.Get(keep ? "ConfirmKeepRoots" : "ConfirmResetRoots");
        if (await Confirm(title,saved.Id + "\n" + Roots + (keep ? "" : "\n" + Effect(differs,oneSide)),title) != 1) return;
        var input = keep ? new AcceptRoots(saved.Id,OptionKeys.KeepValue) : new AcceptRoots(saved.Id,OptionKeys.FirstSyncValue,FirstSyncChoice.DiffersValue(differs),oneSide);
        saved = draft = ScreenHost.Value<PairDef>(await ui.Host.Call("pair.acceptRoots",input)); if (Alive) Render();
    }
    private async Task<bool> SaveName()
    {
        if (saved.Name != name) { await ui.Host.Call("pair.update",new PairUpdate(saved.Id,Name:name)); saved = saved with { Name = name }; }
        return true;
    }
    private async Task<bool> SaveIgnores()
    {
        var (rules,before,changes) = PairDraft.IgnoreChanges(baseline,ignores);
        foreach (var change in changes) { await ui.Host.Call("pair.update",new PairUpdate(saved.Id,IgnoreRuleDelta:change)); if (change.Added) before.Add(change.Rule); else before.Remove(change.Rule); baseline = PairDraft.IgnoreText(before); }
        baseline = ignores = PairDraft.IgnoreText(rules); return true;
    }
    internal void Remove() => Start(async () => {
        if (!CanRemove) return;
        if (Edited || Moving) {
            var resolve = await Confirm(saved.Name,ClientText.Get("SaveRulesPrompt"),ClientText.Get("SaveRules"),ClientText.Get("DiscardRules"));
            if (resolve == 0 || resolve == 1 && !await Save()) return;
            if (resolve == 2) { draft = saved; name = saved.Name; ignores = baseline; folders.Clear(); Render(); }
        }
        var title = ClientText.Get("Remove");
        if (await Confirm(title,Roots + "\n" + ClientText.Get("RemoveConfig"),title) != 1) return;
        var reply = await ui.Host.Request("pair.remove",new RemovePair(saved.Id));
        if (reply.Status == ApiResult.Choice && ScreenHost.Value<Removal>(reply.Value).Choices is {} choices && choices.Contains(OptionKeys.DownloadValue) && choices.Contains(OptionKeys.NowValue)) {
            int choice = await Confirm(title,saved.Name + "\n" + ClientText.Get("RemoveCloudCopies"),ClientText.Get("RemoveDownload"),ClientText.Get("RemoveNow"));
            if (choice == 0) return;
            reply = await ui.Host.Request("pair.remove",new RemovePair(saved.Id,choice == 1 ? OptionKeys.DownloadValue : OptionKeys.NowValue));
        }
        if (reply.IsOk()) ui.Finish(); else ui.Message(ScreenHost.DisplayRefusal(reply) ?? ui.GetString(Resource.String.request_not_completed));
    });
}
