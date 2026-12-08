using Massdex.SyncShark.Desktop.Text;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>Repeated reasons within a folder tree, labelled by the deepest folder all members share.</summary>
public sealed class NoticeGroup
{
    public NoticeRow[] Members { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public bool CanRetry { get; }
    public bool CanIgnore { get; }
    public NoticesViewModel Actions => Members[0].Actions!;
    internal (string Folder, string Reason) Key { get; }
    public bool Expanded => Actions.IsExpanded(this);

    private NoticeGroup(NoticeRow[] members, (string Folder,string Reason) key)
    {
        Members = members; Key = key;
        Title = DesktopText.Format("NoticeGroupTitle", members.Length, key.Reason);
        var folder = PathNames.Parent(members[0].Target.Item.Path!);
        var prefix = PathNames.Key(folder);
        foreach (var row in members)
        {
            var path = PathNames.Key(row.Target.Item.Path!);
            while (folder.Length != 0 && !PathNames.IsUnderKey(path, prefix))
            {
                folder = PathNames.Parent(folder); prefix = PathNames.Key(folder);
            }
        }
        Subtitle = folder.Length == 0 ? members[0].PairName : folder;
        CanRetry = members.All(row => NoticesViewModel.CanRetry(row.Target));
        CanIgnore = members.All(row => NoticesViewModel.CanIgnore(row.Target));
    }

    internal static object[] Build(IEnumerable<NoticeRow> rows) => rows.GroupBy(row => {
        var item = row.Target.Item;
        var cut = item.Path == null ? -1 : PathNames.NextSeparator(item.Path,0);
        return (Folder: cut < 0 ? "" : PathNames.Key(item.Path![..cut]), Reason: item.Text, HasPath: !string.IsNullOrEmpty(item.Path));
    }).SelectMany(group => group.Key.HasPath && group.Key.Reason is {Length: >0} reason && group.Count() > 1
        ? new object[] { new NoticeGroup(group.ToArray(), (group.Key.Folder, reason)) } : group.Cast<object>()).ToArray();
}
