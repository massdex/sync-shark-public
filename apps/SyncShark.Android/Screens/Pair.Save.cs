using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private FirstRunPolicy differs = FirstSyncChoice.DefaultDiffers;
    private string oneSide = FirstSyncChoice.DefaultOneSide;
    /// <summary>Two choices that cannot go together are named here, and nothing is sent.</summary>
    private static void CheckChoices(FirstRunPolicy winner, string single) { if (FirstSyncChoice.Refusal(winner, single) is {} reason) throw new WarningException(reason); }
    private async Task SaveAndClose() { if (await Save() && Alive) ui.Finish(); }
    internal async Task<bool> Save()
    {
        try { await StageTicks(); return await PairDraft.Save(Fresh, Moving, () => RootsSave(true), () => RootsSave(false), SaveFolders, SaveName, SaveIgnores); }
        catch (InvalidDataException e) { ui.Message(e.Message); return false; }
    }
    private async Task<bool> RootsSave(bool create)
    {
        if (PairDraft.MissingFolder(draft,DeviceWords.Device) is {} missing) { ShowError(0,missing); return false; }
        if (create && Invalid is {} invalid) { ShowError(0,invalid,invalidName:string.IsNullOrWhiteSpace(name)); return false; }
        IgnoreRule[] rules;
        try { rules=PairDraft.Ignores(ignores, typedRule); }
        catch (InvalidDataException e) { ShowError(1,e.Message,ignore:true); return false; }
        if (!create && !PairDraft.AccountEditable(saved,Edited)) { ShowError(0,PairDraft.AccountTip(saved,false)); return false; }
        async Task<object?> Send(FolderStateChange[] rows,bool preview) {
            var a = FirstSyncChoice.DiffersValue(differs); var b = oneSide;
            if (!create) return await ui.Host.Call(ScreenHost.Method(CommandKeys.PairsRoot),new AcceptRoots(saved.Id,OptionKeys.FirstSyncValue,a,b,draft.ConnectionId,draft.RemoteRoot,draft.LocalRoot,rows,preview,saved.Roots));
            var reply=await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsAdd),new AddPair(name,draft.LocalRoot,draft.RemoteRoot,draft.ConnectionId,a,b,rules,rows,preview));
            return IgnoreReply(reply) ? reply.Value : null;
        }
        var rows=await selection.Project(List); object? value;
        while(true) {
            CheckChoices(differs,oneSide); FolderStateOutcome[] planned=[];
            var snapshot=listings;
            if(rows.Length!=0) {
                if (await Send(rows,true) is not {} preview) return false;
                planned=FolderChangeBatch.Match(ScreenHost.Value<FolderStates>(preview).Rows,rows,DeviceWords.Device).ToArray();
            }
            if(await AskRoots(create,planned)!=PairQuestions.Accepted) return false;
            CheckChoices(differs,oneSide); // The question can change them.
            if(snapshot!=listings) { var fresh=await selection.Project(List); if(!rows.ToHashSet().SetEquals(fresh)) {rows=fresh;continue;} }
            var wait=create && Alive ? PairQuestions.Wait(ui,ClientText.Get(ClientKey.CreatingPair)) : null;
            try { value=await Send(rows,false); } finally { if(Alive) wait?.Dismiss(); }
            break;
        }
        if (value == null || !Alive) return false;
        var now = ScreenHost.Value<PairDef>(value);
        name = saved.Name; ignores = baseline; typedRule = ""; (differs,oneSide) = (FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide); // All of it is in the answer, and the choices are used up.
        Take(now,PairDraft.IgnoreText(now.Rules.Ignores)); return true;
    }
    private Task<int> AskRoots(bool create,FolderStateOutcome[] rows)
    {
        var again = ClientText.Get(ClientKey.NewFirstSyncTitle); bool whole = draft.RemoteRoot == FolderPicker.Location;
        return PairQuestions.Roots(ui,draft with { Name = name },create ? null : saved,accounts,
            create ? (ClientText.Get(whole ? ClientKey.CreateWholeTitle : ClientKey.CreatePairTitle),ClientText.Get(ClientKey.CreatePair)) : (again,ClientText.Get(ClientKey.Save)),
            create ? (ClientText.Get(ClientKey.CreateRemoveTitle),ClientText.Get(ClientKey.CreateRemove)) : (again,ClientText.Get(ClientKey.SaveAndRemove)),
            rows,differs,oneSide,(winner,single) => (differs,oneSide) = (winner,single));
    }
    private async Task AcceptExisting(bool keep)
    {
        if (Edited) { ui.Message(ClientText.Get(ClientKey.SaveOrDiscardFirst)); return; }
        // The choices made in the question stay until a Reset is accepted, which uses them up; the page shows them.
        try {
            if(await AcceptExisting(ui,saved,accounts,keep,differs,oneSide,(winner,single)=>(differs,oneSide)=(winner,single)) is {} updated) {
                saved=draft=updated; if(!keep)(differs,oneSide)=(FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide);
            }
        } catch(Exception e) when(!ChangedElsewhere(e)) { if(Alive)Render(); throw; } // Else the page is drawn once the pair is read again.
        if(Alive)Render();
    }
    internal static async Task<PairDef?> AcceptExisting(ScreenActivity ui,PairDef pair,System.Collections.Generic.Dictionary<string,string> accounts,
        bool keep,FirstRunPolicy differs,string oneSide,Action<FirstRunPolicy,string>? chosen=null)
    {
        var title=ClientText.Get(keep?ClientKey.ConfirmKeepRootsTitle:ClientKey.ConfirmResetRootsTitle);
        var words=(title,title);
        if(await PairQuestions.Roots(ui,pair,null,accounts,words,words,[],differs,oneSide,keep?null:(winner,single)=>{ (differs,oneSide)=(winner,single); chosen?.Invoke(winner,single); })!=PairQuestions.Accepted)return null;
        // Its folder came back while the question was open: the pair carries on, and a yes to Reset is too late.
        if(!keep && pair.LastError!=null && ui.Pairs.Any(p=>p.Definition.Id==pair.Id && p.Definition.LastError==null))return null;
        if(!keep)CheckChoices(differs,oneSide);
        var input=keep?new AcceptRoots(pair.Id,OptionKeys.KeepValue,ExpectedRoots:pair.Roots)
            :new AcceptRoots(pair.Id,OptionKeys.FirstSyncValue,FirstSyncChoice.DiffersValue(differs),oneSide,ExpectedRoots:pair.Roots);
        return ScreenHost.Value<PairDef>(await ui.Host.Call(ScreenHost.Method(CommandKeys.PairsRoot),input));
    }
    private async Task<bool> SaveName()
    {
        var sent = name;
        if (saved.Name != sent) { await ui.Host.Call(ScreenHost.Method(nameof(PairUpdate)),new PairUpdate(saved.Id,Name:sent)); saved = saved with { Name = sent }; }
        return true;
    }
    private bool IgnoreReply(ApiResult reply)
    {
        if (reply.IsOk()) return true;
        ScreenHost.CheckSave(reply);
        if (reply.Refusal is not (TextKey.InvalidIgnoreValue or TextKey.UnsupportedIgnoreKind)) throw new WarningException(ScreenHost.Failure(reply));
        ShowError(1,ScreenHost.Failure(reply),ignore:true); return false;
    }
    private async Task<bool> SaveIgnores()
    {
        if (ignores == baseline && string.IsNullOrWhiteSpace(typedRule)) return true;
        var submitted=(saved.Id,baseline,ignores,typedRule);
        PairUpdate? edit;
        try { edit=PairDraft.IgnoreEdit(saved.Id,baseline,PairDraft.Ignores(ignores,typedRule)); }
        catch (InvalidDataException e) { ShowError(1,e.Message,ignore:true); return false; }
        if (edit != null) {
            var reply=await ui.Host.Request(ScreenHost.Method(nameof(PairUpdate)),edit);
            if (!Alive || submitted!=(saved.Id,baseline,ignores,typedRule) || !IgnoreReply(reply)) return false;
            baseline=PairDraft.IgnoreText(ScreenHost.Value<PairDef>(reply.Value).Rules.Ignores);
        }
        ignores=baseline; typedRule="";
        if (ignoreField != null) { ignoreField.Text=typedRule; RuleRows(); }
        return true;
    }
    internal void Remove() => Start(async () => {
        if (!CanRemove) return;
        if (Changed) {
            var resolve = await PairQuestions.Unsaved(ui,Unsaved());
            if (resolve == PairQuestions.Cancelled || resolve == PairQuestions.Accepted && !await Save()) return;
            if (resolve == PairQuestions.Alternate) {
                DropFolders(); ShowStates(); InvalidateFolders();
                name = saved.Name; ignores = baseline; typedRule = "";
            }
            if (Alive) Render(); // The page stays when the removal is cancelled.
        }
        if (await RemoveQuestion(ui,saved)) ui.Finish();
    });
    /// <summary>Asks and takes a pair off the list; true once it is gone. A refusal stands on the page.</summary>
    internal static async Task<bool> RemoveQuestion(ScreenActivity ui,PairDef pair)
    {
        if (await PairQuestions.Remove(ui,pair) != PairQuestions.Accepted) return false;
        var reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsRemove),new RemovePair(pair.Id));
        if (reply.Status == ApiResult.Choice && ScreenHost.Value<Removal>(reply.Value).Choices is {} choices && choices.Contains(OptionKeys.DownloadValue) && choices.Contains(OptionKeys.NowValue)) {
            int choice = await PairQuestions.CloudCopies(ui);
            if (choice == PairQuestions.Cancelled) return false;
            reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.PairsRemove),new RemovePair(pair.Id,choice == PairQuestions.Accepted ? OptionKeys.DownloadValue : OptionKeys.NowValue));
        }
        if (reply.IsOk()) return true;
        ScreenHost.CheckSave(reply); ui.Message(ScreenHost.Failure(reply)); return false;
    }
}
