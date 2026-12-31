using System;
using System.ComponentModel;
using System.Collections.Generic;
using SyncShark.Cli.Shared;
using System.Linq;
using System.Threading.Tasks;
using Target = SyncShark.Android.Screens.NoticeRows.Target;
using static SyncShark.Android.Screens.Notices;
using SyncShark.Host.Presentation;
using LogLine = SyncShark.Core.Contracts.LogLine;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

internal sealed class NoticeActions(ScreenActivity ui, Notices notices)
{
    // The order of the menu.
    private static readonly NoticeAction[] Choices = [NoticeAction.UseThisVersion, NoticeAction.ChooseDevice, NoticeAction.ChooseDropbox, NoticeAction.Retry, NoticeAction.Ignore, NoticeAction.MuteFile, NoticeAction.Restore, NoticeAction.Delete,
        NoticeAction.Rename, NoticeAction.Exclude, NoticeAction.KeepNotSynced, NoticeAction.KeepDropboxOnly, NoticeAction.SyncAgain];
    private static readonly NoticeAction[] Roots=[new(OptionKeys.KeepValue,ClientKey.ConfirmKeepRoots),new(OptionKeys.FirstSyncValue,ClientKey.ConfirmResetRoots)];
    internal NoticeAction[] Offered(Target? target)
    {
        if(ui.Away!=null)return []; // A notice of another device is only read here.
        if(target!=null)return NoticeFilter.OffersRootChoices(target.Item,notices.hidden)?Roots:
            Choices.Where(c=>NoticeOffer.Row(target.Item,notices.hidden,c.Word))
                .Select(c=>c==NoticeAction.MuteFile && target.Item.IsFolder ? NoticeAction.MuteFolder : c).ToArray();
        var summaries=notices.scope.Select(t=>t.Item).ToArray();
        return Choices.Where(c=>c.Word!=NoticeOffer.DeleteRefusedVersion && c.Word!=NoticeOffer.Rename && c.Word!=NoticeOffer.SyncAgain && NoticeOffer.Set(summaries,c.Word)).ToArray();
    }
    /// <summary>The IDs of the pairs that the newest status names and that cannot take a Retry now. For every other pair the host answers.</summary>
    internal HashSet<string> WithoutRetry()=>ui.Pairs.Where(p=>!PairStateMapper.CanRetry(p)).Select(p=>p.Definition.Id).ToHashSet();
    internal void Menu(global::Android.Views.View anchor,Target? item)
    {
        var offered=Offered(item);
        if(offered.Length==0)return;
        // The actions offered here act on what they were offered for, also when the list changes while the menu is open.
        var targets=item==null?notices.scope:new[]{item};
        long count=NoticeOffer.Count(targets.Select(t=>t.Item));
        var refused=WithoutRetry();
        var popup=ChoiceMenu.Sheet(ui,item?.Title ?? string.Format(ui.GetString(Resource.String.bulk_actions),count));
        foreach(var choice in offered) {
            bool ignore=choice.Word==NoticeOffer.Ignore, mute=choice.Word==NoticeOffer.Mute;
            var able=choice==NoticeAction.Retry ? targets.Where(t=>!refused.Contains(t.Pair.Definition.Id)).ToArray() : targets;
            ChoiceMenu.Add(popup,item==null ? Label(choice,able==targets ? count : NoticeOffer.Count(able.Select(t=>t.Item))) : Label(choice,item),ignore ? GlyphPaths.Pause : mute ? GlyphPaths.Stop : null,
                ()=>Start(able,item==null,choice),item==null ? null : ignore ? T(ClientKey.IgnoreHint) : mute ? T(ClientKey.MuteHint) : null,able.Length!=0);
        }
        if(item!=null)ActivityRows.Light(popup,anchor);
        popup.Show();
    }
    internal void Start(Target[] targets,bool set,NoticeAction choice)=>ui.Run(()=>Busy(()=>Action(targets,set,choice)));
    /// <summary>Whether the bin could not take this version, so that the user chooses what becomes of it.</summary>
    internal bool Refused(Target target)=>NoticeOffer.Row(target.Item,notices.hidden,NoticeOffer.DeleteRefusedVersion);
    internal string Label(NoticeAction choice,Target target)=>choice.Label switch {
        ClientKey.ConfirmKeepRoots=>T(ClientKey.ConfirmKeepRootsTitle),
        ClientKey.ConfirmResetRoots=>T(ClientKey.ConfirmResetRootsTitle),
        ClientKey.UseThisVersion=>ClientText.Format(choice.Label,ui.GetString(Resource.String.phone)),
        ClientKey.Retry when Refused(target)=>T(ClientKey.TryBinAgain),
        var label=>T(label)
    };
    private static string Label(NoticeAction choice,long count)=>choice.Label switch {
        ClientKey.Retry=>ClientText.Format(ClientKey.NoticeRetryAll,count),
        ClientKey.NoticeIgnore=>count==1?T(ClientKey.IgnoreOneNotice):ClientText.Format(ClientKey.NoticeIgnoreAll,count),
        ClientKey.NoticeUnhide=>ClientText.Format(ClientKey.NoticeUnhideAll,count),
        var label=>T(label)
    };
    internal async Task Busy(Func<Task> work) {
        if (notices.working || !notices.overlay.IsShowing) return;
        notices.working = true;
        notices.live?.Cancel();
        try { await work(); }
        catch (global::SyncShark.Core.Contracts.ItemFailedException e) when (e.Cause == global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed) {
            ui.TryAgain(() => ui.Run(() => Busy(work)), notices.overlay.IsShowing);
        }
        catch (Exception e) when (InlineFolderLoad.Expected(e)) {
            await notices.Load(result:LogFiles.Report(nameof(NoticeActions),e));
        } finally {
            notices.PairsChanged(); // Still working: a status that came during the last read of the action is not taken for the one it was read for.
            notices.working = false;
        }
    }
    private void Confirm(string title, string message, Func<Task> send, string? button = null, bool danger = false) => DetailSheet.Confirmation(ui).SetTitle(title).SetMessage(message)
        .SetNegativeButton(T(ClientKey.Cancel), (_, _) => { }).SetPositiveButton(button ?? title, (_, _) => ui.Run(() => Busy(send)), danger).Show();
    private async Task<Page<TRow>> Preview<TInput,TRow>(string method, TInput input) where TInput : notnull {
        var reply = await ui.Host.Request(method,input);
        var page = reply.IsOk() ? ScreenHost.Value<Page<TRow>>(reply.Value) : null;
        if (NoticePreview.TooLarge(reply,page)) throw new WarningException(T(ClientKey.NoticeSelectFewer));
        return page ?? throw new WarningException(ScreenHost.Failure(reply));
    }
    // One row, or with set the summaries of the filtered set.
    // One function: the one place that picks which request an action sends, so that each action has one branch for a row and for the set.
    private async Task Action(Target[] targets, bool set, NoticeAction c) {
        var (owner,item)=targets[0];
        var id=owner.Definition.Id;
        var title=T(c.Label);
        // Only a row with a path offers an action of its own (NoticeOffer.Row); a set does not use it.
        var path=item.Path ?? string.Empty;
        if(!set && NoticeFilter.OffersRootChoices(item,notices.hidden)) {
            var accounts=await Pair.Accounts(ui);
            if(!notices.overlay.IsShowing)return;
            // The notice says why its pair is stopped, also when the pair was read after it had recovered.
            if(await Pair.AcceptExisting(ui,owner.Definition with {LastError=item.Code},accounts,c.Word==OptionKeys.KeepValue,FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide) is {} updated)
                await notices.Load(changed:owner with {Definition=updated,ProblemText=null});
            return;
        }
        if (c is { State: {} state, Effect: {} kept }) {
            await State(targets,set,c,state,kept);
        } else if (c.Word == NoticeOffer.Rename) {
            await Rename(id,new(path,item.Code!),title);
        } else if (c.Word == NoticeOffer.DeleteRefusedVersion) {
            Confirm(title,ClientText.Format(ClientKey.DeleteConfirmation,owner.Definition.Name,ActivityView.DevicePlace(ui,owner.Definition,path),DeviceWords.Device),danger:true,send:async () => {
                var reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.DeleteNotice),new DeleteRefusedVersion(id,path,item.Version ?? string.Empty)); await notices.Load(result:reply.IsOk() ? null : ScreenHost.Failure(reply)); });
        } else if (c.Word == NoticeOffer.UseThisVersion || c.Word == NoticeOffer.ChooseDevice || c.Word == NoticeOffer.ChooseDropbox) {
            bool useThisVersion=c.Word==NoticeOffer.UseThisVersion;
            var reply=await ui.Host.Request(ScreenHost.Method(useThisVersion ? CommandKeys.UseThisVersion : c.Word==NoticeOffer.ChooseDevice ? CommandKeys.ChooseDevice : CommandKeys.ChooseDropbox),new ItemPath(id,path,item.Code));
            // After a choice between two versions only the notice goes, as on Windows.
            await notices.Load(result:!reply.IsOk() ? ScreenHost.Failure(reply) : useThisVersion ? ClientText.Format(ClientKey.ThisVersionUsed,DeviceWords.Device,DeviceWords.Bin) : null);
        } else if (c.Word == NoticeOffer.Retry || c.Word == NoticeOffer.Ignore || c.Word == NoticeOffer.Restore || c.Word == NoticeOffer.Mute) {
            var method=ScreenHost.Method(c.Word==NoticeOffer.Retry?CommandKeys.Retry:CommandKeys.Ignore);
            if(set) {
                var bound=ui.Host.Bind<ItemList>(method); Func<object,Task<ApiResult>> send=page=>bound((ItemList)page);
                var pages=targets.Select(t=>notices.filter.SetPage(t.Pair.Definition.Id,notices.hidden,t.Item,notices.search)).ToArray();
                long count=NoticeOffer.Count(targets.Select(t=>t.Item));
                if(c.Word==NoticeOffer.Ignore) Confirm(count==1?T(ClientKey.IgnoreOneQuestion):ClientText.Format(ClientKey.IgnoreQuestion,count),
                    count==1?T(ClientKey.IgnoreOneQuestionHint):ClientText.Format(ClientKey.IgnoreQuestionHint,count),()=>Apply(c,pages,send),Label(c,count));
                else Confirm(title,string.Format(ui.GetString(Resource.String.bulk_actions),count),()=>Apply(c,pages,send));
                return;
            }
            var reply=c.Word==NoticeOffer.Retry?await ui.Host.Request(method,new ItemPath(id,path,item.Code)):
                await ui.Host.Request(method,new SetIgnored(id,path,c.Word==NoticeOffer.Ignore,item.Code,Mute:c.Word==NoticeOffer.Mute));
            await notices.Load(result:reply.IsOk()?null:ScreenHost.Failure(reply));
            if(c.Word==NoticeOffer.Mute && reply.IsOk() && notices.overlay.IsShowing)
                ui.Say(ClientText.Format(item.IsFolder?ClientKey.MutedFolderNow:ClientKey.MutedNow,targets[0].Title),T(ClientKey.Undo),
                    ()=>Start([targets[0] with {Item=item with {Code=global::SyncShark.Core.Contracts.Text.MutedItemCode}}],false,NoticeAction.Restore),notices.Sheet);
        }
    }
    // The host checks each typed name. The box closes before the Confirm is sent, because its answer waits for the pair's next turn.
    private async Task Rename(string id,RenameLine notice,string title) {
        var method=ScreenHost.Method(nameof(ItemRename));
        async Task<RenameLine> Line(RenameLine asked)=>(await Preview<ItemRename,RenameLine>(method,new(id,[asked],true))).Items.Single();
        var first=await Line(notice);
        if(first.Outcome==NoticeActionResult.Changed) {
            LogFiles.Result(nameof(ClientKey.Rename),NoticeActionResult.Changed);
            await notices.Load(result:T(ClientKey.NoticeChanged)); return;
        }
        if(!notices.overlay.IsShowing)return;
        PairBrowser.AskName(ui,RenameCheck.Explanation([first],DeviceWords.Device)!,async name=>{
            var line=await Line(first with {NewName=name,Outcome=null});
            if(RenameCheck.Status(line,name) is {} wrong) {
                LogFiles.Result(nameof(ClientKey.Rename),ApiResult.Refused);
                return wrong;
            }
            ui.Run(()=>Busy(async()=>{
                var reply=await ui.Host.Request(method,RenameCheck.Confirm(id,[line]));
                await notices.Load(result:reply.IsOk() ? NoticePreview.Result(ScreenHost.Value<NoticeActionResult>(reply.Value),true,DeviceWords.Device) : ScreenHost.Failure(reply));
            }));
            return null;
        },(title,T(ClientKey.RenameNewName),first.NewName!));
    }
    // One yes covers every input. The first one that is refused or fails ends the rest; what was done before it is told with it.
    // One function: all inputs add to the same counts, which the progress, the line in the log and the last message tell, also after a failure.
    private async Task Apply(NoticeAction choice,object[] inputs,Func<object,Task<ApiResult>> send,bool set=true,Action? again=null)
    {
        bool state=choice.State!=null, retry=false;
        var label=state?ClientKey.NoticeStateDone:choice.Word==NoticeOffer.Retry?ClientKey.NoticeRetryQueued:notices.hidden?ClientKey.NoticeRestored:ClientKey.NoticeIgnored;
        var counts=new Dictionary<string,long>(); string? notDone=null, said=null, stopped=LogLine.Stopped;
        string operation=label.ToString(), progress=ClientText.Format(ClientKey.NoticeApplying,T(choice.Label));
        Action<string>? log=null;
        if(set) {
            notices.ShowMessage(progress);
            LogFiles.Start(operation,notices.Id ?? string.Empty);
            log=line=>LogFiles.Result(operation,LogLine.InProgressOutcome,detail:line);
        }
        try {
            foreach(var first in inputs) {
                var input=first;
                for(;;) {
                    if(!state && !notices.overlay.IsShowing)return;
                    ApiResult? reply=null;
                    var (result,stop)=await NoticePreview.Batch(choice.Word,input,async()=>reply=await send(input),ScreenHost.Failure,log);
                    if(result==null) {
                        bool refused=reply?.IsOk()==false;
                        if(refused)stopped=reply!.Status;
                        said=state && refused ? ScreenHost.Failure(reply!) : stop;
                        retry=reply is { Status: ApiResult.Failed, Refusal: global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed };
                        break;
                    }
                    foreach(var (word,count) in result.Counts)counts[word]=counts.GetValueOrDefault(word)+count;
                    notDone??=result.FirstNotDone;
                    if(set)notices.ShowMessage(ClientText.Format(ClientKey.HomeDetailPair,progress,Total()));
                    if(result.Next==null)break;
                    input=((ItemList)input) with {After=result.Next};
                }
                if(said!=null)break;
            }
            if(said==null)stopped=null;
        } catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            said=LogFiles.Report(nameof(NoticeActions),e);
        } finally {
            // What was not done counts as failed, as on Windows.
            long done=counts.GetValueOrDefault(NoticeActionResult.Done);
            if(set)LogFiles.Summary(operation,done,counts.Values.Sum()-done,notDone ?? stopped);
        }
        await notices.Load(result:said==null ? Total() : counts.Count==0 ? said : ClientText.Format(ClientKey.HomeDetailPair,Total(),said));
        // The new previews hold what is still to be done, of every pair.
        if(retry && again!=null)ui.TryAgain(again,notices.overlay.IsShowing);
        string Total()
        {
            if(state)return NoticePreview.Result(new(counts,notDone),false,DeviceWords.Device);
            long done=counts.GetValueOrDefault(NoticeActionResult.Done), changed=counts.GetValueOrDefault(NoticeActionResult.Changed);
            var text=label==ClientKey.NoticeIgnored && done==1?T(ClientKey.OneNoticeIgnored):ClientText.Format(label,done);
            return changed==0?text:ClientText.Format(ClientKey.HomeDetailPair,text,ClientText.Format(ClientKey.NoticeChangedCount,changed));
        }
    }
    // Each reason of each pair is previewed, one question is asked for all of them, and each pair gets one Save of the rows the host admitted.
    // Both requests name the folders the pair had at the click, so that a yes never acts on others.
    private async Task State(Target[] targets,bool set,NoticeAction c,string state,ClientKey kept) {
        var method=ScreenHost.Method(CommandKeys.PairsExclude);
        var previews=new List<(Target Target,string? Notice,IReadOnlyList<FolderStateOutcome> Rows)>();
        foreach (var target in targets) {
            var (owner,item)=target; var id=owner.Definition.Id; var code=set ? notices.filter.Notice(item) : item.Code;
            var request=(set ? notices.filter.SetPreview(id,item,state,notices.search) : new SetExclusion(id,[new(item.Path ?? string.Empty,state,Notice:code)],true)) with { ExpectedRoots=owner.Definition.Roots };
            previews.Add((target,code,(await Preview<SetExclusion,FolderStateOutcome>(method,request)).Items));
            if (!notices.overlay.IsShowing) return;
        }
        var lines=previews.Where(p=>p.Rows.Count!=0).GroupBy(p=>p.Target.Pair.Definition.Id).SelectMany(pair=>new[]{set ? pair.First().Target.Pair.Definition.Name : pair.First().Target.Item.Path,
            NoticePreview.Lines(pair.SelectMany(p=>p.Rows),kept.ToString(),DeviceWords.Device)});
        var batches=previews.Select(p=>(p.Target,p.Notice,Rows:NoticePreview.Admitted(p.Rows,DeviceWords.Device))).Where(p=>p.Rows is not [])
            .Select(p=>FolderChangeBatch.Batch(p.Target.Pair.Definition.Id,p.Rows.Select(o=>(o.Path,state,(string?)null,(string?)null)),p.Notice,FolderChangeBatch.Outcomes(p.Rows)) with { ExpectedRoots=p.Target.Pair.Definition.Roots })
            .GroupBy(b=>b.Id).Select(pair=>pair.First() with { Rows=pair.SelectMany(b=>b.Rows).ToArray() }).ToArray();
        if (batches.Length==0) { await notices.Load(result:string.Join(Environment.NewLine,lines.DefaultIfEmpty(T(ClientKey.NoticeChanged)))); return; }
        // Only a folder kept on one side offers Sync Again: it asks nothing and says what happens to the files of both copies, and once where a replaced version is.
        IEnumerable<string> effects=c.Word==NoticeOffer.SyncAgain ? previews.SelectMany(p=>p.Rows).Select(FolderChangeText.Nested).Append(ClientText.Format(ClientKey.BinRecovery,DeviceWords.Device)) : [];
        Confirm(T(c.Label),string.Join(Environment.NewLine,lines.Concat(effects).Where(s=>!string.IsNullOrEmpty(s))),
            () => Apply(c,batches,batch => ui.Host.Request(method,(SetExclusion)batch),set,() => ui.Run(() => Busy(() => State(targets,set,c,state,kept)))));
    }
}
