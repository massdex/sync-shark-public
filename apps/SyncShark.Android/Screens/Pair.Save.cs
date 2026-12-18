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
        var a = new EditorChoice(ui,form, ui.GetString(Resource.String.when_files_differ), FirstSyncChoice.Differs.Select(v => FirstSyncChoice.DiffersText(v, DeviceWords.Device)).ToArray(), FirstSyncChoice.Differs.ToList().IndexOf(initial));
        var b = new EditorChoice(ui,form, ui.GetString(Resource.String.files_on_one_side), FirstSyncChoice.OneSide.Select(FirstSyncChoice.OneSideText).ToArray(), FirstSyncChoice.OneSide.ToList().IndexOf(single));
        var effect=ui.Label(string.Empty,form);
        void Update() {
            if (a.Index<0 || b.Index<0) return;
            var left=FirstSyncChoice.Differs[a.Index]; var right=FirstSyncChoice.OneSide[b.Index];
            effect.Text=FirstSyncChoice.Effect(left,right,DeviceWords.Device,DeviceWords.Bin); changed(left,right);
        }
        a.Changed += Update; b.Changed += Update; Update();
    }
    private static string Effect(FirstRunPolicy winner, string single) =>
        FirstSyncChoice.Refusal(winner, single) is {} reason ? throw new WarningException(reason) : FirstSyncChoice.Effect(winner, single, DeviceWords.Device, DeviceWords.Bin);
    private static async Task<int> Confirm(ScreenActivity ui,string title, string message, string positive, string alternate = null)
    {
        if (ui.IsFinishing || ui.IsDestroyed || ui.Token.IsCancellationRequested) return 0;
        var answer = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = DetailSheet.Confirmation(ui).SetTitle(title).SetMessage(message).SetPositiveButton(positive, (_,_) => answer.TrySetResult(1)).SetNegativeButton(Resource.String.cancel, (_,_) => answer.TrySetResult(0));
        if (alternate != null) builder.SetNeutralButton(alternate, (_,_) => answer.TrySetResult(2));
        var dialog = builder.Dialog; dialog.DismissEvent += (_,_) => answer.TrySetResult(0); dialog.Show();
        using var cancellation = ui.Token.Register(() => answer.TrySetCanceled()); return await answer.Task;
    }
    private static string Roots(PairDef pair,System.Collections.Generic.Dictionary<string,string> accounts) =>
        string.Join("\n",pair.Name,pair.LocalRoot,pair.RemoteRoot,AccountName.Label(accounts,pair.ConnectionId));
    private async Task SaveAndClose() { if (await Save() && Alive) ui.Finish(); }
    internal async Task<bool> Save()
    {
        try { if(projectUnchanged) { await selection.StageUnchanged(saved,folders,List); projectUnchanged=false; } return await PairDraft.Save(Fresh, Moving, () => RootsSave(true), () => RootsSave(false), SaveFolders, SaveName, SaveIgnores); }
        catch (InvalidDataException e) { ui.Message(e.Message); return false; }
    }
    private async Task<bool> RootsSave(bool create)
    {
        var title = create ? ui.GetString(Resource.String.editor_create_question) : ClientText.Get("ConfirmResetRoots");
        if (PairDraft.MissingFolder(draft,DeviceWords.Device) is {} missing) { ShowError(0,missing); return false; }
        if (create && PairDraft.Invalid(draft,name,FolderAccess.Exists,DeviceWords.Device) is {} invalid) { ShowError(0,invalid,invalidName:string.IsNullOrWhiteSpace(name)); return false; }
        IgnoreRule[] rules;
        try { rules=PairDraft.Ignores(ignores, ""); }
        catch (InvalidDataException e) { ShowError(1,e.Message,ignore:true); return false; }
        var a = FirstSyncChoice.DiffersValue(differs); var b = oneSide;
        if (!create && !PairDraft.AccountEditable(saved,Edited)) { ShowError(0,PairDraft.AccountTip(saved,false)); return false; }
        var submitted=(draft,name,ignores);
        async Task<object> Send(FolderStateChange[] rows,bool preview) {
            if (!create) return await ui.Host.Call(ScreenHost.Method(CommandKeys.PairsRoot),new AcceptRoots(saved.Id,OptionKeys.FirstSyncValue,a,b,draft.ConnectionId,draft.RemoteRoot,draft.LocalRoot,rows,preview,saved.Roots));
            var reply=await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsAdd),new AddPair(name,draft.LocalRoot,draft.RemoteRoot,draft.ConnectionId,a,b,rules,rows,preview));
            return IgnoreReply(reply) ? reply.Value : null;
        }
        var rows=await selection.Project(List); object value;
        while(true) {
            var snapshot=listings;var summary=RootSummary(create)+Environment.NewLine+ClientText.Get(ClientKey.ScopeNoRemoval);
            if(rows.Length!=0) {
                if (await Send(rows,true) is not {} preview) return false;
                var planned=ScreenHost.Value<FolderStates>(preview);
                summary+="\n\n"+string.Join("\n",FolderChangeBatch.Match(planned.Rows,rows,DeviceWords.Device).Select(o=>string.Join("\n",o.Path,FolderChangeText.StateName(o.State,DeviceWords.Device),FolderChangeText.Explanation(o.Outcome,DeviceWords.Device,DeviceWords.Bin),FolderChangeText.Counts(o))));
            }
            if(await Confirm(ui,title,summary,create ? ui.GetString(Resource.String.picker_create) : title)!=1) return false;
            if(snapshot!=listings) { var fresh=await selection.Project(List); if(!rows.ToHashSet().SetEquals(fresh)) {rows=fresh;continue;} }
            value=await Send(rows,false);break;
        }
        if (value == null || !Alive || submitted!=(draft,name,ignores)) return false;
        saved = draft = ScreenHost.Value<PairDef>(value); name = saved.Name; baseline = ignores = PairDraft.IgnoreText(saved.Rules.Ignores);
        return true;
    }
    private string RootSummary(bool create)
    {
        var remote = create ? draft.RemoteRoot : string.Format(ui.GetString(Resource.String.editor_move_path),saved.RemoteRoot,draft.RemoteRoot);
        return string.Format(ui.GetString(Resource.String.editor_root_summary),ui.GetString(Resource.String.pair_name),name,
            ui.GetString(Resource.String.editor_phone_folder),draft.LocalRoot,ui.GetString(Resource.String.editor_dropbox_folder),remote,
            ClientText.Get(ClientKey.Account),AccountName.Label(accounts,draft.ConnectionId),ui.GetString(Resource.String.editor_first_sync),
            FirstSyncChoice.DiffersText(differs,DeviceWords.Device),FirstSyncChoice.OneSideText(oneSide),Effect(differs,oneSide));
    }
    private async Task AcceptExisting(bool keep)
    {
        if (Edited) { ui.Message(ClientText.Get("SaveOrDiscardFirst")); return; }
        if(await AcceptExisting(ui,saved,accounts,keep,differs,oneSide) is {} updated) {
            saved=draft=updated;
            if(Alive)Render();
        }
    }
    internal static async Task<PairDef> AcceptExisting(ScreenActivity ui,PairDef pair,System.Collections.Generic.Dictionary<string,string> accounts,
        bool keep,FirstRunPolicy differs,string oneSide)
    {
        var title=ClientText.Get(keep?ClientKey.ConfirmKeepRoots:ClientKey.ConfirmResetRoots);
        var summary=Roots(pair,accounts)+(keep?string.Empty:"\n"+Effect(differs,oneSide));
        if(await Confirm(ui,title,summary,ui.GetString(keep?Resource.String.keep_roots:Resource.String.reset_roots))!=1)return null;
        var input=keep?new AcceptRoots(pair.Id,OptionKeys.KeepValue,ExpectedRoots:pair.Roots)
            :new AcceptRoots(pair.Id,OptionKeys.FirstSyncValue,FirstSyncChoice.DiffersValue(differs),oneSide,ExpectedRoots:pair.Roots);
        return ScreenHost.Value<PairDef>(await ui.Host.Call(ScreenHost.Method(CommandKeys.PairsRoot),input));
    }
    private async Task<bool> SaveName()
    {
        if (saved.Name != name) { await ui.Host.Call(ScreenHost.Method(nameof(PairUpdate)),new PairUpdate(saved.Id,Name:name)); saved = saved with { Name = name }; }
        return true;
    }
    private bool IgnoreReply(ApiResult reply)
    {
        if (reply.IsOk()) return true;
        if (reply.Refusal is not (TextKey.InvalidIgnoreValue or TextKey.UnsupportedIgnoreKind)) throw new WarningException(ScreenHost.DisplayRefusal(reply) ?? ui.GetString(Resource.String.request_not_completed));
        ShowError(1,ScreenHost.DisplayRefusal(reply),ignore:true); return false;
    }
    private async Task<bool> SaveIgnores()
    {
        if (ignores == baseline) return true;
        var submitted=(saved.Id,baseline,ignores);
        PairUpdate edit;
        try { edit=PairDraft.IgnoreEdit(saved.Id,baseline,PairDraft.Ignores(ignores,"")); }
        catch (InvalidDataException e) { ShowError(1,e.Message,ignore:true); return false; }
        if (edit != null) {
            var reply=await ui.Host.Request(ScreenHost.Method(nameof(PairUpdate)),edit);
            if (!Alive || submitted!=(saved.Id,baseline,ignores) || !IgnoreReply(reply)) return false;
            baseline=PairDraft.IgnoreText(ScreenHost.Value<PairDef>(reply.Value).Rules.Ignores);
        }
        ignores=baseline; return true;
    }
    internal void Remove() => Start(async () => {
        if (!CanRemove) return;
        if (Edited || Moving) {
            var resolve = await Confirm(ui,saved.Name,ClientText.Get("SaveRulesPrompt"),ClientText.Get("SaveRules"),ClientText.Get("DiscardRules"));
            if (resolve == 0 || resolve == 1 && !await Save()) return;
            if (resolve == 2) { draft = saved; name = saved.Name; ignores = baseline; folders.Clear(); Render(); }
        }
        var title = ClientText.Get("Remove");
        if (await Confirm(ui,title,Roots(saved,accounts) + "\n" + ClientText.Get("RemoveConfig"),title) != 1) return;
        var reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsRemove),new RemovePair(saved.Id));
        if (reply.Status == ApiResult.Choice && ScreenHost.Value<Removal>(reply.Value).Choices is {} choices && choices.Contains(OptionKeys.DownloadValue) && choices.Contains(OptionKeys.NowValue)) {
            int choice = await Confirm(ui,title,saved.Name + "\n" + ClientText.Get("RemoveCloudCopies"),ClientText.Get("RemoveDownload"),ClientText.Get("RemoveNow"));
            if (choice == 0) return;
            reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsRemove),new RemovePair(saved.Id,choice == 1 ? OptionKeys.DownloadValue : OptionKeys.NowValue));
        }
        if (reply.IsOk()) ui.Finish(); else ui.Message(ScreenHost.DisplayRefusal(reply) ?? ui.GetString(Resource.String.request_not_completed));
    });
}
