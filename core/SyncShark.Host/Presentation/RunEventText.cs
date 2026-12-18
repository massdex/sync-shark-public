using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using SyncShark.Dropbox;

namespace SyncShark.Host.Presentation;

/// <summary>The wording of one run event: what was done, waited for or failed, and which operation it shows as.</summary>
public static class RunEventText
{
    /// <summary>Whether the event is a change that took effect on one side.</summary>
    public static bool IsCompletedEffect(RunEvent item) =>
        item.Kind == RunEventKind.Effect && item.Outcome is nameof(Side.Local) or nameof(Side.Remote);

    /// <summary>Whether the event is a completed move that names its previous path.</summary>
    public static bool HasMovePaths(RunEvent item) => IsCompletedEffect(item) && MovePaths(item);
    private static bool MovePaths(RunEvent item) => item.Path.Length != 0 && item.Detail.Length != 0 &&
        MoveOperation.IsMove(item.What);

    private static string FailureKey(RunEvent item) => nameof(RunEventKind.Failed) + item.What;

    /// <summary>Whether the event is a failure of the Explorer status bookkeeping rather than of a file change.</summary>
    public static bool IsExplorerStatusFailure(RunEvent item) => item.Kind == RunEventKind.Effect && item.Outcome == nameof(RunEventKind.Failed) &&
        FailureKey(item) is "FailedReconcilePin" or "FailedMarkAgreedRoot";

    /// <summary>The words for what the event did, waited for or failed to do, given the client's device and bin words.</summary>
    public static string ActionText(RunEvent item, string device, string bin)
    {
        if (item.Kind == RunEventKind.Wait) return item.What switch {
            "" => ClientText.Get(ClientKey.ActivityRateWait),
            DropboxProtocol.ListFolder or DropboxProtocol.ListFolderContinue or DropboxProtocol.ListFolderLongpoll => ClientText.Get(ClientKey.ActivityListingWait),
            _ => ClientText.Find(nameof(RunEventKind.Wait) + item.What, device, bin) ?? ClientText.Get(ClientKey.ActivitySessionWait) };
        if (item.Kind == RunEventKind.Failed || item.Outcome == nameof(RunEventKind.Failed))
            return ClientText.Find(FailureKey(item), device, bin) ?? ClientText.Get(ClientKey.ActivityItemFailed);
        var op = DisplayOperation(item);
        return IsCompletedEffect(item) && ClientText.Find("Effect" + op, device, bin) is {} text ? text :
            string.Join(" ", new[] { item.What, item.Outcome }.Where(value => !string.IsNullOrEmpty(value)));
    }

    /// <summary>The operation the event shows as: a move within one folder shows as a rename.</summary>
    public static string DisplayOperation(RunEvent item)
    {
        var op = item.What;
        if ((IsCompletedEffect(item) || item.Outcome == LogLine.InProgressOutcome) && MovePaths(item) && PathNames.Same(PathNames.Parent(item.Path), PathNames.Parent(item.Detail)))
            op = op is nameof(Op.MoveLocal) or nameof(Op.RenameCaseLocal) ? nameof(Op.RenameCaseLocal) : nameof(Op.RenameCaseRemote);
        return op;
    }
}
