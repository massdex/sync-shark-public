using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>The activity filter's meaning: checked choices are ORed within each section and ANDed between sections.</summary>
public static class ActivityMatch
{
    /// <summary>The operation choices in display order: each one's wording key, which is also its value, and its icon.</summary>
    public static readonly (string Key, string Icon)[] Operations = [
        ("FilterUpload","FilterUpload"), ("FilterDownload","download"), ("FilterFolderCreated","folder"), ("Rename","edit"),
        ("FilterMove","FilterMove"), ("FilterDelete","delete"), ("FilterOnline","cloud"), (nameof(ClientKey.KeepOnPc),"computer"), ("RunOutcomeFailed","attention"), ("FilterWait","history")];

    /// <summary>Whether an event passes the checked operations and file types; an empty section passes everything.</summary>
    public static bool Matches(RunEvent item, IReadOnlySet<string> operations, IReadOnlySet<FileGroup> types) => (operations.Count == 0 || operations.Contains(Operation(item))) &&
        (types.Count == 0 || Group(item) is {} group && types.Contains(group));

    internal static FileGroup? Group(RunEvent item) => item.Kind is RunEventKind.Effect or RunEventKind.Failed && item.Path.Length != 0
        ? IsFolder(item) ? FileGroup.Folders : FileTypes.FromExtension(Path.GetExtension(item.Path)) : null;

    internal static bool Shown(string show,RunEventKind kind,bool marker,bool statusFailure) => kind==RunEventKind.Stage
        ? marker && show!=ActivityFilter.FileChanges
        : show!=ActivityFilter.Runs && (show!=ActivityFilter.FileChanges || kind==RunEventKind.Effect && !statusFailure);

    /// <summary>Whether the event concerns a folder, including folder creations from older logs.</summary>
    public static bool IsFolder(RunEvent item) => item.IsFolder || CreatesFolder(item);

    /// <summary>Whether the operation created a folder rather than acting on an existing one.</summary>
    public static bool CreatesFolder(RunEvent item) => item.What is nameof(Op.CreateLocalFolder) or nameof(Op.CreateRemoteFolder);

    internal static string Operation(RunEvent item) => item.Kind switch {
        RunEventKind.Wait => "FilterWait",
        RunEventKind.Failed => "RunOutcomeFailed",
        RunEventKind.Effect when item.Outcome == nameof(RunEventKind.Failed) => "RunOutcomeFailed",
        RunEventKind.Effect when CreatesFolder(item) => "FilterFolderCreated",
        RunEventKind.Effect => RunEventText.DisplayOperation(item) switch {
            nameof(Op.Upload) => "FilterUpload", nameof(Op.Download) => "FilterDownload",
            nameof(Op.RenameCaseLocal) or nameof(Op.RenameCaseRemote) => "Rename",
            nameof(Op.MoveLocal) or nameof(Op.MoveRemote) => "FilterMove",
            nameof(Op.DeleteLocal) or nameof(Op.DeleteRemote) => "FilterDelete",
            nameof(Op.Release) or nameof(Op.PlaceOnline) => "FilterOnline", nameof(Op.Keep) => nameof(ClientKey.KeepOnPc), _ => string.Empty },
        _ => string.Empty };
}
