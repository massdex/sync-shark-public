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

    /// <summary>Whether the event is something that failed.</summary>
    public static bool IsFailure(RunEvent item) => ActivityMatch.Operation(item) == nameof(ClientKey.RunOutcomeFailed);

    private const string NoticeShort = nameof(NoticeShort);

    /// <summary>The short words for a notice reason, the same in Notices and on a failed row; null for a reason without them.</summary>
    public static string? ShortReason(string? reason, string device, string bin) => ClientText.Find(NoticeShort + reason, device, bin);

    /// <summary>The notice reason a failed item was recorded with; null when the line holds none. Its values or an error can follow it.</summary>
    public static TextKey? Reason(RunEvent item) => IsFailure(item) &&
        EnumNames.TryExact<TextKey>(string.Concat(item.Detail.TakeWhile(char.IsAsciiLetterOrDigit)), out var reason) ? reason : null;

    /// <summary>The whole sentence for a recorded reason, about the past where that is agreed.</summary>
    public static string Sentence(TextKey reason, string path) => reason == TextKey.FailDropboxNoPermission
        ? ClientText.Format(ClientKey.FailedDropboxNoPermissionThen, PathNames.Name(path))
        : Text.Get(reason, (TextArg.Path, path), (TextArg.Message, "")).TrimEnd();

    private static string FailureKey(RunEvent item) => nameof(RunEventKind.Failed) + item.What;

    /// <summary>Whether the event is a failure of the Explorer status bookkeeping rather than of a file change.</summary>
    public static bool IsExplorerStatusFailure(RunEvent item) => item.Kind == RunEventKind.Effect && item.Outcome == nameof(RunEventKind.Failed) &&
        FailureKey(item) is "FailedReconcilePin" or "FailedMarkAgreedRoot";

    /// <summary>The words for what the event did, waited for or failed to do, given the client's device and bin words.</summary>
    public static string ActionText(RunEvent item, string device, string bin)
    {
        if (item.Kind == RunEventKind.Wait) return item.What switch {
            "" => ClientText.Get(ClientKey.ActivityRateWaited),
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
        if ((IsCompletedEffect(item) || item.IsWorking) && MovePaths(item) && PathNames.Same(PathNames.Parent(item.Path), PathNames.Parent(item.Detail)))
            op = op is nameof(Op.MoveLocal) or nameof(Op.RenameCaseLocal) ? nameof(Op.RenameCaseLocal) : nameof(Op.RenameCaseRemote);
        return op;
    }
}
