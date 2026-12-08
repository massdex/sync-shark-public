using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using global::Android.App;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Screens;

public sealed partial class Main
{
    /// <summary>Offers actions on the selected notice only; dismissing the overlay changes nothing.</summary>
    private async Task ShowNotices()
    {
        var home = page;
        var notices = new List<(PairInfo Pair, ItemInfo Notice)>();
        foreach (var pair in await Rows<PairInfo>("pair.list", after => new PageFrom(after))) {
            if (page != home) return;
            if (pair.Notices is not > 0) continue;
            var rows = await Rows<ItemInfo>("item.list", after => new ItemList(pair.Definition.Id, ItemList.Notices, after));
            notices.AddRange(rows.Select(n => (pair, n)));
        }
        if (page != home || notices.Count == 0) return;
        var labels = notices.Select(n => $"{n.Pair.Definition.Name}: {n.Notice.Path}\n{n.Notice.Text}").ToArray();
        new AlertDialog.Builder(this).SetTitle("Notices").SetItems(labels, (_, e) => {
            var (pair, notice) = notices[e.Which];
            if (notice.Path == null) return;
            if (notice.Code is nameof(TextKey.InfoAppearedOnPc) or nameof(TextKey.InfoAppearedInDropbox)) {
                new AlertDialog.Builder(this).SetTitle(notice.Text)
                    .SetItems(new[] { "Sync again", "Keep not synced" }, (_, choice) => Run(async () => {
                    var state = await Preview(pair.Definition.Id, new FolderStateChange(notice.Path));
                    if (page != home) return;
                    var row = state.Rows.Single();
                    if (!row.Appeared) { Home(); return; }
                    if (choice.Which == 0) EditFolder(pair, row, new Dictionary<string, FolderStateChange>(PathNames.Comparer), FolderStateChange.Synced);
                    else {
                        await Call("pair.setExclusion", new SetExclusion(pair.Definition.Id, [new(row.Path, FolderStateChange.NotSynced)]));
                        if (page == home) Home();
                    }
                })).SetNegativeButton("Close", (_, _) => { }).Show();
                return;
            }
            var actions = notice.Actions ?? [];
            if (actions.Length == 0) return;
            new AlertDialog.Builder(this).SetTitle(notice.Text)
                .SetItems(actions, (_, choice) => Run(async () => {
                    switch (actions[choice.Which]) {
                        case "retry": await Call("item.retry", new ItemPath(pair.Definition.Id, notice.Path)); break;
                        case "ignore": await Call("item.setIgnored", new SetIgnored(pair.Definition.Id, notice.Path, true)); break;
                        case "deleteRefusedVersion" when notice.Version != null:
                            new AlertDialog.Builder(this).SetMessage($"Delete the refused version of {notice.Path}?")
                                .SetNegativeButton("Cancel", (_, _) => { }).SetPositiveButton("Delete version", (_, _) => Run(async () => {
                                    await Call("item.deleteRefusedVersion", new DeleteRefusedVersion(pair.Definition.Id, notice.Path, notice.Version));
                                    if (page == home) Home();
                                })).Show();
                            return;
                        default: return;
                    }
                    if (page == home) Home();
                })).SetNegativeButton("Close", (_, _) => { }).Show();
        }).SetNegativeButton("Close", (_, _) => { }).Show();
    }
}
