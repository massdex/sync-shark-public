using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>The activity filter's meaning: checked choices are ORed within each section and ANDed between sections.</summary>
public static class ActivityMatch
{
    /// <summary>The operation choices in display order: each one's wording key, which is also its value, and its icon.</summary>
    public static readonly (string Key, string Icon)[] Operations = [
        (nameof(ClientKey.FilterUpload),nameof(ClientKey.FilterUpload)), (nameof(ClientKey.FilterDownload),"download"), (nameof(ClientKey.FilterFolderCreated),"folder"), (nameof(ClientKey.Rename),"edit"),
        (nameof(ClientKey.FilterMove),nameof(ClientKey.FilterMove)), (nameof(ClientKey.FilterDelete),"delete"), (nameof(ClientKey.FilterOnline),"cloud"), (nameof(ClientKey.KeepOnDevice),"computer"),
        (nameof(ClientKey.RunOutcomeFailed),"attention"), (nameof(ClientKey.FilterWait),"history")];

    /// <summary>Whether an event passes the checked operations and file types; an empty section passes everything.</summary>
    public static bool Matches(RunEvent item, IReadOnlySet<string> operations, IReadOnlySet<FileGroup> types) => (operations.Count == 0 || operations.Contains(Operation(item))) &&
        (types.Count == 0 || Group(item) is {} group && types.Contains(group));

    internal static FileGroup? Group(RunEvent item) => item.Kind is RunEventKind.Effect or RunEventKind.Failed && item.Path.Length != 0
        ? IsFolder(item) ? FileGroup.Folders : FileTypes.FromExtension(Path.GetExtension(item.Path)) : null;

    internal static bool Shown(string show,RunEventKind kind,bool marker,bool statusFailure) => kind==RunEventKind.Stage
        ? marker && show!=ActivityFilter.FileChanges
        : show!=ActivityFilter.Runs && (show!=ActivityFilter.FileChanges || kind==RunEventKind.Effect && !statusFailure);

    /// <summary>Whether this end belongs to that start, which it then replaces.</summary>
    internal static bool Ends(RunHistory end,RunHistory start) => !end.IsRunning && end.Kind==start.Kind && end.Start==start.Start;

    /// <summary>The run as its marker shows it: a start without its end is running only while its log is still written.</summary>
    internal static RunHistory Settled(RunHistory run,bool open) => run.IsRunning && !open ? run with { Outcome=RunHistory.Unexpected } : run;

    /// <summary>Whether the event concerns a folder, including folder creations from older logs.</summary>
    public static bool IsFolder(RunEvent item) => item.IsFolder || CreatesFolder(item);

    /// <summary>Whether the operation created a folder rather than acting on an existing one.</summary>
    public static bool CreatesFolder(RunEvent item) => item.What is nameof(Op.CreateLocalFolder) or nameof(Op.CreateRemoteFolder);

    internal static string Operation(RunEvent item) => item.Kind switch {
        RunEventKind.Wait => nameof(ClientKey.FilterWait),
        RunEventKind.Failed => nameof(ClientKey.RunOutcomeFailed),
        RunEventKind.Effect when item.Outcome == nameof(RunEventKind.Failed) => nameof(ClientKey.RunOutcomeFailed),
        RunEventKind.Effect => Tried(item),
        _ => string.Empty };

    /// <summary>The operation choice of what the event did or tried, whatever came of it; empty for one without a choice.</summary>
    public static string Tried(RunEvent item) => CreatesFolder(item) ? nameof(ClientKey.FilterFolderCreated) :
        RunEventText.DisplayOperation(item) switch {
            nameof(Op.Upload) => nameof(ClientKey.FilterUpload), nameof(Op.Download) => nameof(ClientKey.FilterDownload),
            nameof(Op.RenameCaseLocal) or nameof(Op.RenameCaseRemote) => nameof(ClientKey.Rename),
            nameof(Op.MoveLocal) or nameof(Op.MoveRemote) => nameof(ClientKey.FilterMove),
            nameof(Op.DeleteLocal) or nameof(Op.DeleteRemote) => nameof(ClientKey.FilterDelete),
            nameof(Op.Release) or nameof(Op.PlaceOnline) => nameof(ClientKey.FilterOnline), nameof(Op.Keep) => nameof(ClientKey.KeepOnDevice), _ => string.Empty };
}
