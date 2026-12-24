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
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

internal sealed class NoticeActions(ScreenActivity ui, Notices notices)
{
    internal sealed record Choice(string Word, ClientKey Label, string State = null, ClientKey? Effect = null);
    private static readonly Choice[] Choices = [new(NoticeOffer.Retry,ClientKey.NoticeRetry), new(NoticeOffer.Ignore,ClientKey.NoticeIgnore), new(NoticeOffer.Mute,ClientKey.NoticeMuteFile), new(NoticeOffer.Restore,ClientKey.NoticeUnhide),
        new(NoticeOffer.Rename,ClientKey.RenameTitle), new(NoticeOffer.Swap,ClientKey.SwapCharacter), new(NoticeOffer.DeleteRefusedVersion,ClientKey.NoticeDelete),
        new(NoticeOffer.Exclude,ClientKey.NoticeExclude,FolderStateChange.NotSynced,ClientKey.FolderKeepBoth), new(NoticeOffer.KeepNotSynced,ClientKey.KeepNotSynced,FolderStateChange.NotSynced,ClientKey.FolderKeepBoth),
        new(NoticeOffer.KeepDropboxOnly,ClientKey.NoticeKeepDropboxOnly,FolderStateChange.DropboxOnly,ClientKey.NoticeKeptDropboxOnly), new(NoticeOffer.SyncAgain,ClientKey.NoticeSyncAgain,FolderStateChange.Synced,ClientKey.FolderSynced)];
    private static readonly Choice[] Roots=[new(OptionKeys.KeepValue,ClientKey.ConfirmKeepRoots),new(OptionKeys.FirstSyncValue,ClientKey.ConfirmResetRoots)];
    internal Choice[] Offered(Target target)
    {
        if(target!=null)return NoticeFilter.OffersRootChoices(target.Item,notices.hidden)?Roots:
            Choices.Where(c=>NoticeOffer.Row(target.Item,notices.hidden,c.Word))
                .Select(c=>c.Word==NoticeOffer.Mute && target.Item.IsFolder ? c with {Label=ClientKey.NoticeMuteFolder} : c).ToArray();
        var summaries=notices.scope.Select(t=>t.Item).ToArray();
        return Choices.Where(c=>c.Word!=NoticeOffer.DeleteRefusedVersion && c.Word!=NoticeOffer.SyncAgain &&
            (c.State!=null || IsRename(c)?NoticeOffer.OneSet(summaries,c.Word):NoticeOffer.Set(summaries,c.Word))).ToArray();
    }
    private static bool IsRename(Choice c) => c.Word == NoticeOffer.Rename || c.Word == NoticeOffer.Swap;
    internal void Menu(global::Android.Views.View anchor,Target item)
    {
        var offered=Offered(item);
        if(offered.Length==0)return;
        var popup=ChoiceMenu.Popup(anchor);
        for(int i=0;i<offered.Length;i++) {
            using var title = new Java.Lang.String(offered[i].Label switch {
                ClientKey.ConfirmKeepRoots=>ui.GetString(Resource.String.keep_roots),
                ClientKey.ConfirmResetRoots=>ui.GetString(Resource.String.reset_roots),
                _=>T(offered[i].Label)
            });
            var entry=popup.Menu.Add(0,i,0,title);
            var word=offered[i].Word;
            if(item!=null && (word==NoticeOffer.Mute || word==NoticeOffer.Ignore)) {
                entry.SetIcon(ActivityIcon.Draw(ui,null,ui.Appearance.Badges,word==NoticeOffer.Mute?GlyphPaths.Stop:GlyphPaths.Pause,Resource.Dimension.shell_icon_size));
                popup.SetForceShowIcon(true);
            }
        }
        popup.MenuItemClick+=(_,e)=>{e.Handled=true;ui.Run(()=>Busy(()=>Action(item,offered[e.Item.ItemId])));};
        popup.Show();
    }
    internal async Task Busy(Func<Task> work) {
        if (notices.working || !notices.overlay.IsShowing) return;
        notices.working = true;
        notices.live?.Cancel();
        try { await work(); }
        catch (global::SyncShark.Core.Contracts.ItemFailedException e) when (e.Cause == global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed) {
            ui.TryAgain(() => ui.Run(() => Busy(work)));
        }
        catch (Exception e) when (e is WarningException or System.IO.IOException or InvalidOperationException or System.Text.Json.JsonException) {
            await notices.Load(result:e is WarningException ? e.Message : ui.GetString(Resource.String.request_not_completed));
        } finally { notices.working = false; }
    }
    private void Confirm(string title, string message, Func<Task> send) => DetailSheet.Confirmation(ui).SetTitle(title).SetMessage(message)
        .SetNegativeButton(Resource.String.cancel, (_, _) => { }).SetPositiveButton(title, (_, _) => ui.Run(() => Busy(send))).Show();
    internal async Task<Page<TItem>> Preview<TItem,TInput>(string method, TInput input) {
        var reply = await ui.Host.Request(method,input);
        var page = reply.IsOk() ? ScreenHost.Value<Page<TItem>>(reply.Value) : null;
        if (NoticePreview.TooLarge(reply,page)) throw new WarningException(T(ClientKey.NoticeSelectFewer));
        return page ?? throw new WarningException(ScreenHost.Failure(reply));
    }
    internal async Task Finished<TInput>(string method, TInput input, bool rename, Action again = null) {
        var reply = await ui.Host.Request(method,input);
        if (again != null && reply is { Status: ApiResult.Failed, Refusal: global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed }) {
            ui.TryAgain(again); return;
        }
        await notices.Load(result: reply.IsOk() ? NoticePreview.Result(ScreenHost.Value<NoticeActionResult>(reply.Value),rename,DeviceWords.Device) : ScreenHost.Failure(reply));
    }
    private async Task Action(Target target, Choice c) {
        var item=target?.Item;
        var owner=target?.Pair ?? notices.scope.First().Pair;
        var id=owner.Definition.Id;
        var title=T(c.Label);
        if(item!=null && NoticeFilter.OffersRootChoices(item,notices.hidden)) {
            var accounts=await Pair.Accounts(ui);
            if(!notices.overlay.IsShowing)return;
            if(await Pair.AcceptExisting(ui,owner.Definition,accounts,c.Word==OptionKeys.KeepValue,FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide) is {} updated)
                await notices.Load(changed:owner with {Definition=updated,ProblemText=null});
            return;
        }
        if (IsRename(c)) {
            var swap = c.Word == NoticeOffer.Swap;
            await new NoticeRename(ui,notices,this).Show(item == null ? notices.filter.SetRename(id,notices.filter.Scope.Single(),swap,notices.search) : new ItemRename(id,[new(item.Path,item.Code)],true,Part:swap ? notices.filter.Part : null),swap);
        } else if (c.State != null) {
            if (c.Word == NoticeOffer.SyncAgain) {
                notices.Choose(ui.GetString(Resource.String.when_files_differ),FirstSyncChoice.Differs.Select(d=>FirstSyncChoice.DiffersText(d,DeviceWords.Device)).ToArray(), d =>
                    notices.Choose(ui.GetString(Resource.String.files_on_one_side),FirstSyncChoice.OneSide.Select(FirstSyncChoice.OneSideText).ToArray(), o => {
                        var winner=FirstSyncChoice.Differs[d]; var single=FirstSyncChoice.OneSide[o];
                        ui.Run(()=>Busy(()=> FirstSyncChoice.Refusal(winner,single) is {} refused ? notices.Load(result:refused) :
                            State(owner,item,c,FirstSyncChoice.DiffersValue(winner),single,FirstSyncChoice.Effect(winner,single,DeviceWords.Device,DeviceWords.Bin))));
                    }));
            } else await State(owner,item,c);
        } else if (c.Word == NoticeOffer.DeleteRefusedVersion) {
            Confirm(title,string.Format(ui.GetString(Resource.String.delete_question),item.Path),async () => {
                var reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.DeleteNotice),new DeleteRefusedVersion(id,item.Path,item.Version)); await notices.Load(result:reply.IsOk() ? null : ScreenHost.Failure(reply)); });
        } else {
            var method=ScreenHost.Method(c.Word==NoticeOffer.Retry?CommandKeys.Retry:CommandKeys.Ignore);
            if(item==null) {
                var send=ui.Host.BindBatch(method);
                var pages=notices.scope.Select(t=>notices.filter.SetPage(t.Pair.Definition.Id,notices.hidden,t.Item,notices.search)).ToArray();
                Confirm(title,string.Format(ui.GetString(Resource.String.bulk_actions),NoticeOffer.Count(notices.filter.Scope)),()=>Apply(c,send,pages));
                return;
            }
            var reply=c.Word==NoticeOffer.Retry?await ui.Host.Request(method,new ItemPath(id,item.Path,item.Code)):
                await ui.Host.Request(method,new SetIgnored(id,item.Path,c.Word==NoticeOffer.Ignore,item.Code,Mute:c.Word==NoticeOffer.Mute));
            await notices.Load(result:reply.IsOk()?null:ScreenHost.Failure(reply));
        }
    }
    private async Task Apply(Choice choice,Func<ItemList,Task<ApiResult>> send,ItemList[] pages)
    {
        var label=choice.Word==NoticeOffer.Retry?ClientKey.NoticeRetryQueued:notices.hidden?ClientKey.NoticeRestored:ClientKey.NoticeIgnored;
        long done=0,changed=0;
        var progress=ClientText.Format(ClientKey.NoticeApplying,T(choice.Label));
        notices.ShowMessage(progress);
        foreach(var first in pages) {
            var query=first;
            do {
                if(!notices.overlay.IsShowing)return;
                var (result,stop)=await NoticePreview.Batch(choice.Word,query,()=>send(query),ScreenHost.Failure,
                    line=>global::Android.Util.Log.Info(nameof(NoticeActions),line));
                if(stop!=null) {
                    await notices.Load(result:ClientText.Format(ClientKey.HomeDetailPair,Summary(),stop));
                    return;
                }
                done+=result.Counts.GetValueOrDefault(NoticeActionResult.Done);
                changed+=result.Counts.GetValueOrDefault(NoticeActionResult.Changed);
                notices.ShowMessage(ClientText.Format(ClientKey.HomeDetailPair,progress,Summary()));
                query=query with {After=result.Next};
            } while(query.After!=null);
        }
        await notices.Load(result:Summary());
        string Summary()=>changed==0?ClientText.Format(label,done):ClientText.Format(ClientKey.HomeDetailPair,
            ClientText.Format(label,done),ClientText.Format(ClientKey.NoticeChangedCount,changed));
    }
    private async Task State(PairInfo owner,ItemInfo item,Choice c,string differs=null,string single=null,string effect=null) {
        var id=owner.Definition.Id; var code=item?.Code ?? notices.filter.Notice(notices.filter.Scope.Single());
        var request=item==null ? notices.filter.SetPreview(id,notices.filter.Scope.Single(),c.State,notices.search) : new SetExclusion(id,[new(item.Path,c.State,differs,single,Notice:code)],true);
        var method=ScreenHost.Method(CommandKeys.PairsExclude);
        var page=await Preview<FolderStateOutcome,SetExclusion>(method,request);
        if (!notices.overlay.IsShowing) return;
        var admitted=NoticePreview.Admitted(page.Items,DeviceWords.Device);
        var message=NoticePreview.Lines(page.Items,c.Effect.Value.ToString(),DeviceWords.Device);
        if (admitted.Length==0) { await notices.Load(result:message); return; }
        var confirmed=FolderChangeBatch.Batch(id,admitted.Select(o=>(o.Path,c.State,single!=null ? differs : null,single)),code,FolderChangeBatch.Outcomes(admitted));
        Confirm(T(c.Label),string.Join(Environment.NewLine,new[]{item?.Path??owner.Definition.Name,message,effect}.Where(s=>s!=null)),
            () => Finished(method,confirmed,false,() => ui.Run(() => Busy(() => State(owner,item,c,differs,single,effect)))));
    }
}
