using System;
using System.ComponentModel;
using System.Collections.Generic;
using SyncShark.Cli.Shared;
using System.Linq;
using System.Threading.Tasks;
using Target = SyncShark.Android.Screens.NoticeRows.Target;
using static SyncShark.Android.Screens.Notices;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using LogLine = SyncShark.Core.Contracts.LogLine;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

internal sealed class NoticeActions(ScreenActivity ui, Notices notices)
{
    // The order of the menu.
    private static readonly NoticeAction[] Choices = [NoticeAction.UseThisVersion, NoticeAction.Retry, NoticeAction.Ignore, NoticeAction.MuteFile, NoticeAction.Restore, NoticeAction.Rename, NoticeAction.Swap, NoticeAction.Delete,
        NoticeAction.Exclude, NoticeAction.KeepNotSynced, NoticeAction.KeepDropboxOnly, NoticeAction.SyncAgain];
    private static readonly NoticeAction[] Roots=[new(OptionKeys.KeepValue,ClientKey.ConfirmKeepRoots),new(OptionKeys.FirstSyncValue,ClientKey.ConfirmResetRoots)];
    internal NoticeAction[] Offered(Target target)
    {
        if(target!=null)return NoticeFilter.OffersRootChoices(target.Item,notices.hidden)?Roots:
            Choices.Where(c=>NoticeOffer.Row(target.Item,notices.hidden,c.Word))
                .Select(c=>c==NoticeAction.MuteFile && target.Item.IsFolder ? NoticeAction.MuteFolder : c).ToArray();
        var summaries=notices.scope.Select(t=>t.Item).ToArray();
        return Choices.Where(c=>c.Word!=NoticeOffer.DeleteRefusedVersion && c.Word!=NoticeOffer.SyncAgain &&
            (IsRename(c)?NoticeOffer.OneSet(summaries,c.Word):NoticeOffer.Set(summaries,c.Word))).ToArray();
    }
    private static bool IsRename(NoticeAction c) => c.Word == NoticeOffer.Rename || c.Word == NoticeOffer.Swap;
    internal void Menu(global::Android.Views.View anchor,Target item)
    {
        var offered=Offered(item);
        if(offered.Length==0)return;
        // The actions offered here act on what they were offered for, also when the list changes while the menu is open.
        var targets=item==null?notices.scope:new[]{item};
        long count=NoticeOffer.Count(targets.Select(t=>t.Item));
        var popup=ChoiceMenu.Popup(anchor,item?.Title ?? string.Format(ui.GetString(Resource.String.bulk_actions),count));
        foreach(var choice in offered) {
            bool ignore=choice.Word==NoticeOffer.Ignore, mute=choice.Word==NoticeOffer.Mute;
            ChoiceMenu.Add(popup,item==null ? Label(choice,count) : Label(choice,item),ignore ? GlyphPaths.Pause : mute ? GlyphPaths.Stop : null,
                ()=>Start(targets,item==null,choice),item==null ? null : ignore ? T(ClientKey.IgnoreHint) : mute ? T(ClientKey.MuteHint) : null);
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
        ClientKey.NoticeIgnore=>ClientText.Format(ClientKey.NoticeIgnoreAll,count),
        ClientKey.NoticeUnhide=>ClientText.Format(ClientKey.NoticeUnhideAll,count),
        var label=>T(label)
    };
    internal async Task Busy(Func<Task> work) {
        if (notices.working || !notices.overlay.IsShowing) return;
        notices.working = true;
        notices.live?.Cancel();
        try { await work(); }
        catch (global::SyncShark.Core.Contracts.ItemFailedException e) when (e.Cause == global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed) {
            ui.TryAgain(() => ui.Run(() => Busy(work)));
        }
        catch (Exception e) when (InlineFolderLoad.Expected(e)) {
            await notices.Load(result:LogFiles.Report(nameof(NoticeActions),e));
        } finally { notices.working = false; }
    }
    private void Confirm(string title, string message, Func<Task> send, string button = null, bool danger = false) => DetailSheet.Confirmation(ui).SetTitle(title).SetMessage(message)
        .SetNegativeButton(T(ClientKey.Cancel), (_, _) => { }).SetPositiveButton(button ?? title, (_, _) => ui.Run(() => Busy(send)), danger).Show();
    internal async Task<Page<TItem>> Preview<TItem,TInput>(string method, TInput input) {
        var reply = await ui.Host.Request(method,input);
        var page = reply.IsOk() ? ScreenHost.Value<Page<TItem>>(reply.Value) : null;
        if (NoticePreview.TooLarge(reply,page)) throw new WarningException(T(ClientKey.NoticeSelectFewer));
        return page ?? throw new WarningException(ScreenHost.Failure(reply));
    }
    internal async Task Renamed(ItemRename input, bool set) {
        const string operation = nameof(ClientKey.RenameDoneCount);
        NoticeActionResult result = null; string stopped = LogLine.Stopped;
        if (set) LogFiles.Start(operation,input.Pair);
        ApiResult reply;
        try {
            reply = await ui.Host.Request(ScreenHost.Method(nameof(ItemRename)),input);
            stopped = reply.IsOk() ? null : reply.Status;
            if (stopped == null) result = ScreenHost.Value<NoticeActionResult>(reply.Value);
        } finally { if (set) Summary(operation,result?.Counts,result?.FirstNotDone ?? stopped); }
        await notices.Load(result: result != null ? NoticePreview.Result(result,true,DeviceWords.Device) : ScreenHost.Failure(reply));
    }
    // What was not done counts as failed, as on Windows.
    private static void Summary(string operation, IReadOnlyDictionary<string,long> counts, string stopped) {
        long done = counts?.GetValueOrDefault(NoticeActionResult.Done) ?? 0;
        LogFiles.Summary(operation,done,(counts?.Values.Sum() ?? 0)-done,stopped);
    }
    // One row, or with set the summaries of the filtered set.
    private async Task Action(Target[] targets, bool set, NoticeAction c) {
        var (owner,item)=targets[0];
        var id=owner.Definition.Id;
        var title=T(c.Label);
        if(!set && NoticeFilter.OffersRootChoices(item,notices.hidden)) {
            var accounts=await Pair.Accounts(ui);
            if(!notices.overlay.IsShowing)return;
            if(await Pair.AcceptExisting(ui,owner.Definition,accounts,c.Word==OptionKeys.KeepValue,FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide) is {} updated)
                await notices.Load(changed:owner with {Definition=updated,ProblemText=null});
            return;
        }
        if (IsRename(c)) {
            var swap = c.Word == NoticeOffer.Swap;
            await new NoticeRename(ui,notices,this).Show(set ? notices.filter.SetRename(id,item,swap,notices.search) : new ItemRename(id,[new(item.Path,item.Code)],true,Part:swap ? notices.filter.Part : null),swap);
        } else if (c.State != null) {
            if (c.Word == NoticeOffer.SyncAgain) {
                notices.Choose(T(ClientKey.FirstDiffers),FirstSyncChoice.Differs.Select(d=>FirstSyncChoice.DiffersText(d,DeviceWords.Device)).ToArray(), d =>
                    notices.Choose(T(ClientKey.FirstOneSide),FirstSyncChoice.OneSide.Select(FirstSyncChoice.OneSideText).ToArray(), o => {
                        var winner=FirstSyncChoice.Differs[d]; var single=FirstSyncChoice.OneSide[o];
                        ui.Run(()=>Busy(()=> FirstSyncChoice.Refusal(winner,single) is {} refused ? notices.Load(result:refused) :
                            State(targets,set,c,FirstSyncChoice.DiffersValue(winner),single,FirstSyncChoice.Effect(winner,single,DeviceWords.Device,rejoin:true))));
                    }));
            } else await State(targets,set,c);
        } else if (c.Word == NoticeOffer.DeleteRefusedVersion) {
            Confirm(title,ClientText.Format(ClientKey.DeleteConfirmation,owner.Definition.Name,ActivityView.DevicePlace(ui,owner.Definition,item.Path),DeviceWords.Device),danger:true,send:async () => {
                var reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.DeleteNotice),new DeleteRefusedVersion(id,item.Path,item.Version)); await notices.Load(result:reply.IsOk() ? null : ScreenHost.Failure(reply)); });
        } else if (c.Word == NoticeOffer.UseThisVersion) {
            var reply=await ui.Host.Request(ScreenHost.Method(CommandKeys.UseThisVersion),new ItemPath(id,item.Path,item.Code));
            await notices.Load(result:reply.IsOk() ? ClientText.Format(ClientKey.ThisVersionUsed,DeviceWords.Device,DeviceWords.Bin) : ScreenHost.Failure(reply));
        } else if (c.Word == NoticeOffer.Retry || c.Word == NoticeOffer.Ignore || c.Word == NoticeOffer.Restore || c.Word == NoticeOffer.Mute) {
            var method=ScreenHost.Method(c.Word==NoticeOffer.Retry?CommandKeys.Retry:CommandKeys.Ignore);
            if(set) {
                var send=ui.Host.Bind<ItemList>(method);
                var pages=targets.Select(t=>notices.filter.SetPage(t.Pair.Definition.Id,notices.hidden,t.Item,notices.search)).ToArray();
                long count=NoticeOffer.Count(targets.Select(t=>t.Item));
                // The agreed question has no form for one notice.
                if(c.Word==NoticeOffer.Ignore && count>1) Confirm(ClientText.Format(ClientKey.IgnoreQuestion,count),ClientText.Format(ClientKey.IgnoreQuestionHint,count),()=>Apply(c,send,pages),Label(c,count));
                else Confirm(title,string.Format(ui.GetString(Resource.String.bulk_actions),count),()=>Apply(c,send,pages));
                return;
            }
            var reply=c.Word==NoticeOffer.Retry?await ui.Host.Request(method,new ItemPath(id,item.Path,item.Code)):
                await ui.Host.Request(method,new SetIgnored(id,item.Path,c.Word==NoticeOffer.Ignore,item.Code,Mute:c.Word==NoticeOffer.Mute));
            await notices.Load(result:reply.IsOk()?null:ScreenHost.Failure(reply));
            // The message has words for a file only.
            if(c.Word==NoticeOffer.Mute && reply.IsOk() && !item.IsFolder && notices.overlay.IsShowing)
                ui.Say(ClientText.Format(ClientKey.MutedNow,targets[0].Title),T(ClientKey.Undo),
                    ()=>Start([targets[0] with {Item=item with {Code=global::SyncShark.Core.Contracts.Text.MutedItemCode}}],false,NoticeAction.Restore),notices.Sheet);
        }
    }
    private async Task Apply(NoticeAction choice,Func<ItemList,Task<ApiResult>> send,ItemList[] pages)
    {
        var label=choice.Word==NoticeOffer.Retry?ClientKey.NoticeRetryQueued:notices.hidden?ClientKey.NoticeRestored:ClientKey.NoticeIgnored;
        long done=0,changed=0;
        string operation=label.ToString(), stopped=LogLine.Stopped, said=null;
        var progress=ClientText.Format(ClientKey.NoticeApplying,T(choice.Label));
        notices.ShowMessage(progress);
        LogFiles.Start(operation,notices.Id ?? string.Empty);
        try {
            foreach(var first in pages) {
                var query=first;
                do {
                    if(!notices.overlay.IsShowing)return;
                    var (result,stop)=await NoticePreview.Batch(choice.Word,query,()=>send(query),ScreenHost.Failure,
                        line=>LogFiles.Result(operation,LogLine.InProgressOutcome,detail:line));
                    if(stop!=null) {
                        said=stop;
                        break;
                    }
                    done+=result.Counts.GetValueOrDefault(NoticeActionResult.Done);
                    changed+=result.Counts.GetValueOrDefault(NoticeActionResult.Changed);
                    notices.ShowMessage(ClientText.Format(ClientKey.HomeDetailPair,progress,Total()));
                    query=query with {After=result.Next};
                } while(query.After!=null);
                if(said!=null) break;
            }
            if(said==null) stopped=null;
        } finally { LogFiles.Summary(operation,done,changed,stopped); }
        await notices.Load(result:said==null ? Total() : ClientText.Format(ClientKey.HomeDetailPair,Total(),said));
        string Total()=>changed==0?ClientText.Format(label,done):ClientText.Format(ClientKey.HomeDetailPair,
            ClientText.Format(label,done),ClientText.Format(ClientKey.NoticeChangedCount,changed));
    }
    // Each reason of each pair is previewed, one question is asked for all of them, and each pair gets one Save of the rows the host admitted.
    private async Task State(Target[] targets,bool set,NoticeAction c,string differs=null,string single=null,string effect=null) {
        var method=ScreenHost.Method(CommandKeys.PairsExclude);
        var previews=new List<(Target Target,string Notice,IReadOnlyList<FolderStateOutcome> Rows)>();
        foreach (var target in targets) {
            var (owner,item)=target; var id=owner.Definition.Id; var code=set ? notices.filter.Notice(item) : item.Code;
            var request=set ? notices.filter.SetPreview(id,item,c.State,notices.search) : new SetExclusion(id,[new(item.Path,c.State,differs,single,Notice:code)],true);
            previews.Add((target,code,(await Preview<FolderStateOutcome,SetExclusion>(method,request)).Items));
            if (!notices.overlay.IsShowing) return;
        }
        var lines=previews.Where(p=>p.Rows.Count!=0).GroupBy(p=>p.Target.Pair.Definition.Id).SelectMany(pair=>new[]{set ? pair.First().Target.Pair.Definition.Name : pair.First().Target.Item.Path,
            NoticePreview.Lines(pair.SelectMany(p=>p.Rows),c.Effect.Value.ToString(),DeviceWords.Device)});
        var batches=previews.Select(p=>(p.Target,p.Notice,Rows:NoticePreview.Admitted(p.Rows,DeviceWords.Device))).Where(p=>p.Rows.Length!=0)
            .Select(p=>FolderChangeBatch.Batch(p.Target.Pair.Definition.Id,p.Rows.Select(o=>(o.Path,c.State,single!=null ? differs : null,single)),p.Notice,FolderChangeBatch.Outcomes(p.Rows)))
            .GroupBy(b=>b.Id).Select(pair=>pair.First() with { Rows=pair.SelectMany(b=>b.Rows).ToArray() }).ToArray();
        if (batches.Length==0) { await notices.Load(result:string.Join(Environment.NewLine,lines)); return; }
        Confirm(T(c.Label),string.Join(Environment.NewLine,lines.Append(effect).Where(s=>s!=null)),
            () => Save(method,batches,set,() => ui.Run(() => Busy(() => State(targets,set,c,differs,single,effect)))));
    }
    // One yes covers every pair. The first Save that fails stops the rest; what was done before it is told with it.
    private async Task Save(string method,SetExclusion[] batches,bool set,Action again) {
        const string operation=nameof(ClientKey.NoticeStateDone);
        var counts=new Dictionary<string,long>(); string notDone=null, stop=null, stopped=LogLine.Stopped; bool retry=false;
        if (set) LogFiles.Start(operation,notices.Id ?? string.Empty);
        try {
            foreach (var batch in batches) {
                var reply=await ui.Host.Request(method,batch);
                if (!reply.IsOk()) {
                    retry=reply is { Status: ApiResult.Failed, Refusal: global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed };
                    stop=ScreenHost.Failure(reply);
                    stopped=reply.Status;
                    break;
                }
                var result=ScreenHost.Value<NoticeActionResult>(reply.Value);
                foreach (var (word,count) in result.Counts) counts[word]=counts.GetValueOrDefault(word)+count;
                notDone??=result.FirstNotDone;
            }
            if (stop==null) stopped=null;
        } finally { if (set) Summary(operation,counts,notDone ?? stopped); }
        var done=counts.Count==0 ? null : NoticePreview.Result(new(counts,notDone),false,DeviceWords.Device);
        await notices.Load(result:done==null || stop==null ? done ?? stop : ClientText.Format(ClientKey.HomeDetailPair,done,stop));
        // The new previews hold what is still to be done, of every pair.
        if (retry) ui.TryAgain(again);
    }
}
