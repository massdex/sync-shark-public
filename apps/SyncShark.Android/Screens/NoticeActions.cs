using System;
using System.ComponentModel;
using System.Collections.Generic;
using SyncShark.Cli.Shared;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using static SyncShark.Android.Screens.Notices;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed class NoticeActions(ScreenActivity ui, Notices notices)
{
    internal sealed record Choice(string Word, ClientKey Label, string State = null, ClientKey? Effect = null);
    private static readonly Choice[] Choices = [new(NoticeOffer.Retry,ClientKey.NoticeRetry), new(NoticeOffer.Ignore,ClientKey.NoticeIgnore), new(NoticeOffer.Restore,ClientKey.NoticeUnhide),
        new(NoticeOffer.Rename,ClientKey.RenameTitle), new(NoticeOffer.Swap,ClientKey.SwapCharacter), new(NoticeOffer.DeleteRefusedVersion,ClientKey.NoticeDelete),
        new(NoticeOffer.Exclude,ClientKey.NoticeExclude,FolderStateChange.NotSynced,ClientKey.FolderKeepBoth), new(NoticeOffer.KeepNotSynced,ClientKey.KeepNotSynced,FolderStateChange.NotSynced,ClientKey.FolderKeepBoth),
        new(NoticeOffer.KeepDropboxOnly,ClientKey.NoticeKeepDropboxOnly,FolderStateChange.DropboxOnly,ClientKey.NoticeKeptDropboxOnly), new(NoticeOffer.SyncAgain,ClientKey.NoticeSyncAgain,FolderStateChange.Synced,ClientKey.FolderSynced)];
    internal Choice[] Offered(ItemInfo item) => Choices.Where(c => item != null ? NoticeOffer.Row(item, notices.hidden, c.Word) :
        c.Word != NoticeOffer.DeleteRefusedVersion && c.Word != NoticeOffer.SyncAgain && (c.State != null || IsRename(c) ? NoticeOffer.OneSet(notices.filter.Scope,c.Word) : NoticeOffer.Set(notices.filter.Scope,c.Word))).ToArray();
    private static bool IsRename(Choice c) => c.Word == NoticeOffer.Rename || c.Word == NoticeOffer.Swap;
    internal void Menu(global::Android.Views.View anchor,ItemInfo item)
    {
        var offered=Offered(item);
        if(offered.Length==0)return;
        var popup=new global::Android.Widget.PopupMenu(ui,anchor);
        for(int i=0;i<offered.Length;i++) {
            using var title = new Java.Lang.String(T(offered[i].Label));
            popup.Menu.Add(0,i,0,title);
        }
        popup.MenuItemClick+=(_,e)=>{e.Handled=true;ui.Run(()=>Busy(()=>Action(item,offered[e.Item.ItemId])));};
        popup.Show();
    }
    internal async Task Busy(Func<Task> work) {
        if (notices.working || !notices.overlay.IsShowing) return;
        notices.working = true;
        try { await work(); }
        catch (Exception e) when (e is WarningException or System.IO.IOException or InvalidOperationException or System.Text.Json.JsonException) {
            await notices.Load(result:e is WarningException ? e.Message : ui.GetString(Resource.String.request_not_completed));
        } finally { notices.working = false; }
    }
    private string Device => ui.GetString(Resource.String.editor_phone);
    private void Confirm(string title, string message, Func<Task> send) => new Google.Android.Material.Dialog.MaterialAlertDialogBuilder(ui).SetTitle(title).SetMessage(message)
        .SetNegativeButton(Resource.String.cancel, (_, _) => { }).SetPositiveButton(title, (_, _) => ui.Run(() => Busy(send))).Show();
    internal async Task<Page<TItem>> Preview<TItem,TInput>(string method, TInput input) {
        var reply = await ui.Host.Request(method,input);
        var page = reply.IsOk() ? ScreenHost.Value<Page<TItem>>(reply.Value) : null;
        if (NoticePreview.TooLarge(reply,page)) throw new WarningException(T(ClientKey.NoticeSelectFewer));
        return page ?? throw new WarningException(ScreenHost.Failure(reply));
    }
    internal async Task Finished<TInput>(string method, TInput input, bool rename) {
        var reply = await ui.Host.Request(method,input);
        await notices.Load(result: reply.IsOk() ? NoticePreview.Result(ScreenHost.Value<NoticeActionResult>(reply.Value),rename,Device) : ScreenHost.Failure(reply));
    }
    private async Task Action(ItemInfo item, Choice c) {
        var id = notices.Id; var title = T(c.Label);
        if (IsRename(c)) {
            var swap = c.Word == NoticeOffer.Swap;
            await new NoticeRename(ui,notices,this).Show(item == null ? notices.filter.SetRename(id,notices.filter.Scope.Single(),swap,notices.search) : new ItemRename(id,[new(item.Path,item.Code)],true,Part:swap ? notices.filter.Part : null),swap);
        } else if (c.State != null) {
            if (c.Word == NoticeOffer.SyncAgain) {
                notices.Choose(ui.GetString(Resource.String.when_files_differ),FirstSyncChoice.Differs.Select(d=>FirstSyncChoice.DiffersText(d,Device)).ToArray(), d =>
                    notices.Choose(ui.GetString(Resource.String.files_on_one_side),FirstSyncChoice.OneSide.Select(FirstSyncChoice.OneSideText).ToArray(), o => {
                        var winner=FirstSyncChoice.Differs[d]; var single=FirstSyncChoice.OneSide[o];
                        ui.Run(()=>Busy(()=> FirstSyncChoice.Refusal(winner,single) is {} refused ? notices.Load(result:refused) :
                            State(item,c,FirstSyncChoice.DiffersValue(winner),single,FirstSyncChoice.Effect(winner,single,Device,ui.GetString(Resource.String.editor_bin)))));
                    }));
            } else await State(item,c);
        } else if (c.Word == NoticeOffer.DeleteRefusedVersion) {
            Confirm(title,string.Format(ui.GetString(Resource.String.delete_question),item.Path),async () => {
                var reply = await ui.Host.Request(ScreenHost.Method(CommandKeys.DeleteNotice),new DeleteRefusedVersion(id,item.Path,item.Version)); await notices.Load(result:reply.IsOk() ? null : ScreenHost.Failure(reply)); });
        } else {
            async Task Apply() {
                int tried = 0, failed = 0; string first = null;
                await foreach (var row in Targets(item)) {
                    if (!NoticeOffer.Row(row,notices.hidden,c.Word)) continue;
                    if (!notices.overlay.IsShowing) return;
                    var reply = c.Word == NoticeOffer.Retry ? await ui.Host.Request(ScreenHost.Method(CommandKeys.Retry),new ItemPath(id,row.Path,row.Code)) : await ui.Host.Request(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,row.Path,c.Word==NoticeOffer.Ignore,row.Code));
                    tried++;
                    if (!reply.IsOk()) { failed++; first ??= ScreenHost.Failure(reply); }
                }
                await notices.Load(result:item != null ? first : failed == 0 ? ClientText.Format(ClientKey.NoticeStateDone,tried) : ClientText.Format(ClientKey.NoticeGroupFailed,failed,tried,first));
            }
            if (item == null) Confirm(title,string.Format(ui.GetString(Resource.String.bulk_actions),NoticeOffer.Count(notices.filter.Scope)),Apply); else await Apply();
        }
    }
    private async IAsyncEnumerable<ItemInfo> Targets(ItemInfo item) {
        if (item != null) { yield return item; yield break; }
        foreach (var summary in notices.filter.Scope) {
            var query = notices.filter.SetPage(notices.Id,notices.hidden,summary,notices.search);
            while (notices.overlay.IsShowing) {
                var page=ScreenHost.Value<Page<ItemInfo>>(await ui.Host.Call(ScreenHost.Method(nameof(ItemList)),query));
                foreach (var row in page.Items) yield return row;
                if (page.Next==null) break;
                query=query with { After=page.Next };
            }
        }
    }
    private async Task State(ItemInfo item,Choice c,string differs=null,string single=null,string effect=null) {
        var id=notices.Id; var code=item?.Code ?? notices.filter.Notice(notices.filter.Scope.Single());
        var request=item==null ? notices.filter.SetPreview(id,notices.filter.Scope.Single(),c.State,notices.search) : new SetExclusion(id,[new(item.Path,c.State,differs,single,Notice:code)],true);
        var method=ScreenHost.Method(CommandKeys.PairsExclude);
        var page=await Preview<FolderStateOutcome,SetExclusion>(method,request);
        if (!notices.overlay.IsShowing) return;
        var admitted=NoticePreview.Admitted(page.Items);
        var message=NoticePreview.Lines(page.Items,c.Effect.Value.ToString(),Device);
        if (admitted.Length==0) { await notices.Load(result:message); return; }
        var confirmed=NoticePreview.Confirm(id,admitted,c.State,code);
        if(single!=null) confirmed=confirmed with { Rows=confirmed.Rows.Select(r=>r with {Differs=differs,OneSide=single}).ToArray() };
        Confirm(T(c.Label),string.Join(Environment.NewLine,new[]{item?.Path??notices.pair.Definition.Name,message,effect}.Where(s=>s!=null)),()=>Finished(method,confirmed,false));
    }
}
