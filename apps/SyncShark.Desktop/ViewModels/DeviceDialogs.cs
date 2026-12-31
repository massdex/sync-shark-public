using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>The dialogs of a page, closed with Cancel while another device is shown and the page in front shows it.</summary>
internal sealed class DeviceDialogs(IDialogService dialogs, DeviceChoice devices, Func<bool>? showsDevice = null) : IDialogService
{
    // A question can come after an answer that took its time, when another device is shown already.
    private bool Closed => devices.Away && showsDevice?.Invoke() != false;
    /// <inheritdoc/>
    public bool Confirm(ConfirmRequest request) => !Closed && dialogs.Confirm(request);
    /// <inheritdoc/>
    public bool ConfirmFolders(FolderSave form) => !Closed && dialogs.ConfirmFolders(form);
    /// <inheritdoc/>
    public bool ConfirmRename(RenameForm form) => !Closed && dialogs.ConfirmRename(form);
    /// <inheritdoc/>
    public DraftChoice ResolveDraft() => Closed ? DraftChoice.Cancel : dialogs.ResolveDraft();
    /// <inheritdoc/>
    public bool? Choose(ConfirmRequest request) => Closed ? null : dialogs.Choose(request);
    /// <inheritdoc/>
    public string? PickFile(string? initialPath) => Closed ? null : dialogs.PickFile(initialPath);
    /// <inheritdoc/>
    public string[] PickFiles() => Closed ? [] : dialogs.PickFiles();
    /// <inheritdoc/>
    public string? FileName(string current) => Closed ? null : dialogs.FileName(current);
    /// <inheritdoc/>
    public string? PickFolder(string? initialPath, string? title = null) => Closed ? null : dialogs.PickFolder(initialPath, title);
}
