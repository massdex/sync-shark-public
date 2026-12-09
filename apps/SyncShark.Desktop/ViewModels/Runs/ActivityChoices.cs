using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>Checked choices are ORed within each section and ANDed between sections.</summary>
public sealed class ActivityChoices
{
    private readonly HashSet<string> operations = [];
    private readonly HashSet<FileGroup> types = [];
    private bool clearing;
    public IReadOnlyList<ActivityChoice> Operations { get; }
    public IReadOnlyList<ActivityChoice> FileTypes { get; }
    internal bool Active => operations.Count != 0 || types.Count != 0;

    internal ActivityChoices(Action changed)
    {
        ActivityChoice Option<T>(HashSet<T> selected, T id, string key, string icon) => new(DesktopText.Get(key),icon,on => {
            if (on) selected.Add(id); else selected.Remove(id);
            if (!clearing) changed();
        });
        Operations = OperationLabels.Select(op => Option(operations,op.Key,op.Key,op.Icon)).ToArray();
        FileTypes = Enum.GetValues<FileGroup>().Select(type => Option(types,type,nameof(FileGroup) + type,type.ToString())).ToArray();
    }
    private static readonly (string Key, string Icon)[] OperationLabels = [
        ("FilterUpload","FilterUpload"), ("FilterDownload","download"), ("FilterFolderCreated","folder"), ("Rename","edit"),
        ("FilterMove","FilterMove"), ("FilterDelete","delete"), ("FilterOnline","cloud"), ("RunOutcomeFailed","attention"), ("FilterWait","history")];

    internal void Clear()
    {
        clearing = true;
        foreach (var item in Operations.Concat(FileTypes)) item.Selected = false;
        clearing = false;
    }
    internal bool Matches(RunEvent item) => (operations.Count == 0 || operations.Contains(Operation(item))) &&
        (types.Count == 0 || item.Kind is RunEventKind.Effect or RunEventKind.Failed && item.Path.Length != 0 &&
        types.Contains(IsFolder(item) ? FileGroup.Folders : Presentation.FileTypes.FromExtension(Path.GetExtension(item.Path))));

    internal static bool IsFolder(RunEvent item) => item.What is nameof(Op.CreateLocalFolder) or nameof(Op.CreateRemoteFolder);
    private static string Operation(RunEvent item) => item.Kind switch {
        RunEventKind.Wait => "FilterWait",
        RunEventKind.Failed => "RunOutcomeFailed",
        RunEventKind.Effect when item.Outcome == nameof(RunEventKind.Failed) => "RunOutcomeFailed",
        RunEventKind.Effect when IsFolder(item) => "FilterFolderCreated",
        RunEventKind.Effect => DesktopText.DisplayOperation(item) switch {
            nameof(Op.Upload) => "FilterUpload", nameof(Op.Download) => "FilterDownload",
            nameof(Op.RenameCaseLocal) or nameof(Op.RenameCaseRemote) => "Rename",
            nameof(Op.MoveLocal) or nameof(Op.MoveRemote) => "FilterMove",
            nameof(Op.DeleteLocal) or nameof(Op.DeleteRemote) => "FilterDelete",
            nameof(Op.Release) or nameof(Op.PlaceOnline) => "FilterOnline", _ => string.Empty },
        _ => string.Empty };
}
