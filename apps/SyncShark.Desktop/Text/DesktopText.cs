using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using SyncShark.Dropbox;

namespace Massdex.SyncShark.Desktop.Text;

/// <summary>
/// Desktop's entry to the shared wording table (<see cref="ClientText"/>), kept for its existing callers, and the
/// Desktop wording of run events.
/// </summary>
public static class DesktopText
{
    /// <summary>The wording for one key, or the key itself when it is missing.</summary>
    public static string Get(string key) => ClientText.Get(key);

    /// <summary>The wording for one key, or null when the table has none.</summary>
    public static string? Find(string key) => ClientText.Strings.GetValueOrDefault(key);

    /// <summary>The wording for one key with its arguments formatted.</summary>
    public static string Format(string key, params object?[] arguments) => ClientText.Format(key, arguments);

    /// <summary>The Desktop's word for its own side, passed to the shared folder and first-sync wording.</summary>
    internal static string Device => Get("PcNoun");

    /// <summary>Where the Desktop puts removed PC files, passed to the shared folder and first-sync wording.</summary>
    internal static string Bin => Get("RecycleBin");

    internal static bool IsCompletedEffect(global::SyncShark.Cli.Shared.RunEvent item) =>
        item.Kind == global::SyncShark.Cli.Shared.RunEventKind.Effect && item.Outcome is nameof(global::SyncShark.Core.Contracts.Side.Local) or nameof(global::SyncShark.Core.Contracts.Side.Remote);

    internal static bool HasMovePaths(RunEvent item) => IsCompletedEffect(item) && item.Path.Length != 0 && item.Detail.Length != 0 &&
        MoveOperation.IsMove(item.What);

    private static string FailureKey(RunEvent item) => nameof(RunEventKind.Failed) + item.What;

    internal static bool IsExplorerStatusFailure(RunEvent item) => item.Kind == RunEventKind.Effect && item.Outcome == nameof(RunEventKind.Failed) &&
        FailureKey(item) is "FailedReconcilePin" or "FailedMarkAgreedRoot";

    internal static string ActionText(RunEvent item)
    {
        if (item.Kind == RunEventKind.Wait) return item.What switch {
            "" => Get("ActivityRateWait"),
            DropboxProtocol.ListFolder or DropboxProtocol.ListFolderContinue or DropboxProtocol.ListFolderLongpoll => Get("ActivityListingWait"),
            _ => ClientText.Strings.GetValueOrDefault(nameof(RunEventKind.Wait) + item.What, Get("ActivitySessionWait")) };
        if (item.Kind == RunEventKind.Failed || item.Outcome == nameof(RunEventKind.Failed))
            return ClientText.Strings.GetValueOrDefault(FailureKey(item), Get("ActivityItemFailed"));
        var op = DisplayOperation(item);
        return IsCompletedEffect(item) && ClientText.Strings.TryGetValue("Effect" + op, out var text) ? text :
            string.Join(" ", new[] { item.What, item.Outcome }.Where(value => !string.IsNullOrEmpty(value)));
    }

    internal static string DisplayOperation(RunEvent item)
    {
        var op = item.What;
        if (HasMovePaths(item) && PathNames.Same(PathNames.Parent(item.Path), PathNames.Parent(item.Detail)))
            op = op is nameof(Op.MoveLocal) or nameof(Op.RenameCaseLocal) ? nameof(Op.RenameCaseLocal) : nameof(Op.RenameCaseRemote);
        return op;
    }
}
