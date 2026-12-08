using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using global::Android.App;
using global::Android.Widget;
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
        new AlertDialog.Builder(ui).SetTitle(notice.Text).SetItems(actions, (_, choice) => ui.Run(async () => {
            switch (actions[choice.Which]) {
                case "retry": await ui.Host.Call("item.retry", new ItemPath(pair.Definition.Id, notice.Path)); break;
                case "ignore": await ui.Host.Call("item.setIgnored", new SetIgnored(pair.Definition.Id, notice.Path, true)); break;
                case "deleteRefusedVersion" when notice.Version != null: ConfirmDelete(home, pair, notice); return;
                default: return;
            }
            if (ui.Page == home) ui.Home();
        })).SetNegativeButton(Resource.String.close, (_, _) => { }).Show();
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
