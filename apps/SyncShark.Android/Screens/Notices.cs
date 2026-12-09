using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using global::Android.App;
using global::Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Screens;

internal sealed class Notices(Main ui)
{
    /// <summary>Offers actions on the selected notice only; dismissing the overlay changes nothing.</summary>
    internal async Task Show()
    {
        var home = ui.Page;
        var notices = new List<(PairInfo Pair, ItemInfo Notice)>();
        foreach (var pair in await ui.Host.Rows<PairInfo>("pair.list", after => new PageFrom(after))) {
            if (ui.Page != home) return;
            if (pair.Notices is not > 0) continue;
            var rows = await ui.Host.Rows<ItemInfo>("item.list", after => new ItemList(pair.Definition.Id, ItemList.Notices, after));
            notices.AddRange(rows.Select(n => (pair, n)));
        }
        if (ui.Page != home || notices.Count == 0) return;
        var labels = notices.Select(n => string.Format(ui.GetString(Resource.String.notice_row), n.Pair.Definition.Name, n.Notice.Path, n.Notice.Text)).ToArray();
        new AlertDialog.Builder(ui).SetTitle(Resource.String.notices).SetItems(labels, (_, e) => {
            var (pair, notice) = notices[e.Which];
            if (notice.Path == null) return;
            if (notice.Code is nameof(TextKey.InfoAppearedOnPc) or nameof(TextKey.InfoAppearedInDropbox)) Appeared(home, pair, notice);
            else Actions(home, pair, notice);
        }).SetNegativeButton(Resource.String.close, (_, _) => { }).Show();
    }

    private void Appeared(LinearLayout home, PairInfo pair, ItemInfo notice)
    {
        new AlertDialog.Builder(ui).SetTitle(notice.Text)
            .SetItems(new[] { ui.GetString(Resource.String.sync_again), ui.GetString(Resource.String.keep_not_synced) }, (_, choice) => ui.Run(async () => {
                var editor = new Pair(ui);
                var state = await editor.Preview(pair.Definition.Id, new FolderStateChange(notice.Path));
                if (ui.Page != home) return;
                var row = state.Rows.Single();
                if (!row.Appeared) { ui.Home(); return; }
                if (choice.Which == 0) editor.EditFolder(pair, row, new Dictionary<string, FolderStateChange>(PathNames.Comparer), FolderStateChange.Synced);
                else {
                    await ui.Host.Call("pair.setExclusion", new SetExclusion(pair.Definition.Id, [new(row.Path, FolderStateChange.NotSynced)]));
                    if (ui.Page == home) ui.Home();
                }
            })).SetNegativeButton(Resource.String.close, (_, _) => { }).Show();
    }

    private void Actions(LinearLayout home, PairInfo pair, ItemInfo notice)
    {
        var actions = notice.Actions ?? [];
        if (actions.Length == 0) return;
        new AlertDialog.Builder(ui).SetTitle(notice.Text).SetItems(actions, (_, choice) =>
            ui.Run(() => Perform(home, pair, notice, actions[choice.Which])))
            .SetNegativeButton(Resource.String.close, (_, _) => { }).Show();
    }

    private async Task Perform(LinearLayout home, PairInfo pair, ItemInfo notice, string action)
    {
        var id = pair.Definition.Id;
        if (action == "exclude") { await ConfirmState(home, id, notice, FolderStateChange.NotSynced, Resource.String.keep_both_copies_without_syncing_them); return; }
        if (action == JsonNamingPolicy.CamelCase.ConvertName(nameof(KeepDropboxOnly))) { await KeepDropboxOnly(home, id, notice); return; }
        if (action == "rename") { await Rename(home, id, notice); return; }
        if (action == JsonNamingPolicy.CamelCase.ConvertName(nameof(DeleteRefusedVersion)) && notice.Version != null) {
            ConfirmDelete(home, pair, notice);
            return;
        }
        if (action == "retry") await ui.Host.Call("item.retry", new ItemPath(id, notice.Path, notice.Code));
        else if (action == "ignore" || action == "restore")
            await ui.Host.Call(Method(CommandKeys.Ignore), new SetIgnored(id, notice.Path, action == "ignore", notice.Code));
        else throw new InvalidOperationException(ApiResult.Unsupported);
        if (ui.Page == home) ui.Home();
    }

    private static string Method(string key)
    {
        using var doc = CliCatalogResource.Load(typeof(ResourceNames).Assembly, ResourceNames.Cli);
        return CliCatalogResource.Methods(doc.RootElement)[key];
    }

    private Task KeepDropboxOnly(LinearLayout home, string id, ItemInfo notice) =>
        ConfirmState(home, id, notice, FolderStateChange.DropboxOnly, Resource.String.notice_keep_dropbox);

    private async Task ConfirmState(LinearLayout home, string id, ItemInfo notice, string state, int message)
    {
        var method = Method(CommandKeys.PairsExclude);
        var change = new FolderStateChange(notice.Path, state, Notice: notice.Code);
        var request = new SetExclusion(id, [change], Preview: true);
        var preview = ScreenHost.Value<Page<FolderStateOutcome>>(await ui.Host.Call(method, request)).Items.Single();
        if (ui.Page != home) return;
        if (preview.Outcome == NoticeActionResult.OnPc) throw new System.ComponentModel.WarningException(ui.GetString(Resource.String.notice_on_phone));
        if (preview.Outcome == NoticeActionResult.Changed) throw new System.ComponentModel.WarningException(ui.GetString(Resource.String.notice_changed));
        new AlertDialog.Builder(ui).SetTitle(notice.Path).SetMessage(message).SetNegativeButton(Resource.String.cancel, (_, _) => { })
            .SetPositiveButton(Resource.String.save, (_, _) => ui.Run(async () => {
                var confirmed = new SetExclusion(id, [change with { Outcome = preview.Outcome }]);
                Finished(home, await ui.Host.Call(method, confirmed));
            })).Show();
    }

    private async Task Rename(LinearLayout home, string id, ItemInfo notice)
    {
        var request = new ItemRename(id, [new RenameLine(notice.Path, notice.Code)], Preview: true);
        var line = ScreenHost.Value<Page<RenameLine>>(await ui.Host.Call("item.rename", request)).Items.Single();
        if (ui.Page != home) return;
        if (line.Target == null || line.Outcome == NoticeActionResult.Changed)
            throw new System.ComponentModel.WarningException(ui.GetString(Resource.String.notice_changed));
        var name = new EditText(ui) { Text = line.NewName };
        name.SetSingleLine(true);
        new AlertDialog.Builder(ui).SetTitle(Resource.String.notice_rename_dropbox).SetMessage(line.Target).SetView(name)
            .SetNegativeButton(Resource.String.cancel, (_, _) => { }).SetPositiveButton(Resource.String.save, (_, _) => ui.Run(async () => {
                var checkedLine = line;
                if (name.Text != line.NewName) {
                    var edited = line with { NewName = name.Text, Outcome = null };
                    checkedLine = ScreenHost.Value<Page<RenameLine>>(await ui.Host.Call("item.rename", request with { Rows = [edited] })).Items.Single();
                }
                if (ui.Page != home) return;
                if (checkedLine.Outcome != null) throw new InvalidOperationException(checkedLine.Outcome);
                Finished(home, await ui.Host.Call("item.rename", new ItemRename(id, [checkedLine])));
            })).Show();
    }

    private void Finished(LinearLayout home, object reply)
    {
        var result = ScreenHost.Value<NoticeActionResult>(reply);
        if (result.FirstNotDone is {} reason) throw new InvalidOperationException(reason);
        if (ui.Page == home) ui.Home();
    }

    private void ConfirmDelete(LinearLayout home, PairInfo pair, ItemInfo notice)
    {
        new AlertDialog.Builder(ui).SetMessage(string.Format(ui.GetString(Resource.String.delete_question), notice.Path))
            .SetNegativeButton(Resource.String.cancel, (_, _) => { }).SetPositiveButton(Resource.String.delete_version, (_, _) => ui.Run(async () => {
                await ui.Host.Call("item.deleteRefusedVersion", new DeleteRefusedVersion(pair.Definition.Id, notice.Path, notice.Version));
                if (ui.Page == home) ui.Home();
            })).Show();
    }
}
