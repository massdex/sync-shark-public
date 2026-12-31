using System.Collections.ObjectModel;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed partial class FilesViewModel
{
    private readonly Dictionary<Location, string?> folderIds = new();
    private readonly IDialogService? dialogs;
    private (string Account, LiveItem[] Items, bool Copy)? pending;
    private ActionEntry[] entries = [];
    private string childName = "";

    /// <summary>File operations shown in the activity list.</summary>
    public ObservableCollection<FileAction> Actions { get; } = [];

    /// <summary>The preview of the selected file.</summary>
    public FileMedia Media { get; }

    /// <summary>The kept versions of the selected file.</summary>
    public FileVersions Versions { get; }

    /// <summary>Describes the selection waiting for a move or copy destination.</summary>
    public string? PendingCaption => pending is { } p ? ClientText.Format(ClientKey.FilesPending, p.Items.Length, Label(new(p.Account, ""))) : null;

    /// <summary>Actions currently available for the selection.</summary>
    public IReadOnlyList<ActionEntry> RowActions => entries.Where(e => e.Command.CanExecute(null)).ToArray();

    /// <summary>Prompts for a replacement name for the selected item.</summary>
    public AsyncRelayCommand RenameFile { get; private set; } = null!;

    /// <summary>Confirms deletion of the selected items.</summary>
    public AsyncRelayCommand DeleteFiles { get; private set; } = null!;

    /// <summary>Applies the pending move or copy to the current folder.</summary>
    public AsyncRelayCommand PasteHere { get; private set; } = null!;

    /// <summary>Chooses local files to upload.</summary>
    public AsyncRelayCommand UploadPicker { get; private set; } = null!;

    /// <summary>Chooses a local folder to upload.</summary>
    public AsyncRelayCommand UploadFolder { get; private set; } = null!;

    /// <summary>Name entered for the new child folder.</summary>
    public string ChildName { get => childName; set { if (SetProperty(ref childName, value)) NewFolder.RaiseCanExecuteChanged(); } }

    /// <summary>Creates a child folder at the current location.</summary>
    public AsyncRelayCommand NewFolder { get; private set; } = null!;

    /// <summary>Discards the pending move or copy selection.</summary>
    public AsyncRelayCommand CancelPending { get; private set; } = null!;

    /// <summary>Opens or retries the preview for the selected file.</summary>
    public AsyncRelayCommand Preview { get; private set; } = null!;

    private bool Live => !All && Selected.Count > 0 && Selected.All(r => r.Item.Deleted != true && r.Account == null);
    private bool Bound => Live && Selected.All(r => !string.IsNullOrEmpty(r.Item.Id));
    private bool Deleted => !All && Selected.Count > 0 && Selected.All(r => r.Item.Deleted == true);
    private LiveItem[] Operands() => Selected.Select(r => new LiveItem(r.Path, r.Item.Id!, r.Item.Rev)).ToArray();

    private bool Confirm(ClientKey title, ClientKey question, object what, string account) => dialogs?.Confirm(new(ClientText.Get(title),
        ClientText.Format(question, what, Label(new(account, ""))), ClientText.Get(title), ClientText.Get(ClientKey.Cancel), true)) == true;

    // Asked for exactly the items about to be sent, so a retry never deletes or restores what an earlier answer did not cover.
    internal bool Allowed(IFileSelection[] requests) => requests switch
    {
        [ItemDelete delete, ..] => Confirm(ClientKey.FilesDelete, ClientKey.FilesDeleteQuestion, requests.Sum(r => r.Count), delete.Account),
        [ItemRestore restore, ..] => Confirm(ClientKey.FilesRestore, ClientKey.FilesRestoreQuestion,
            requests is [{ Count: 1 } only] ? PathNames.Name(only.PathAt(0)) : requests.Sum(r => r.Count), restore.Account),
        _ => true,
    };

    private async Task RunAction<T>(T request, ClientKey label) where T : class, IFileSelection
    {
        if (!Allowed([request])) return;
        var action = new FileAction(this, HostMethods.For<T>(), label);
        Actions.Add(action);
        await action.Run(request);
    }

    private void SetUpActions()
    {
        Preview = Command(LoadPreview, () => Live && Selected.Count == 1 && Selected[0].Item.Preview);
        RenameFile = Command(Rename, () => Bound && Selected.Count == 1);
        DeleteFiles = Command(() => RunAction(new ItemDelete(Current.Account, Operands()), ClientKey.FilesDelete),
            () => Bound && Selected.All(r => r.Item.IsFolder || !string.IsNullOrEmpty(r.Item.Rev))); // A file is deleted only in the version that was shown.
        UploadPicker = Command(() => UploadPaths(dialogs?.PickFiles() ?? [], Current), () => CanCreate);
        UploadFolder = Command(() => UploadPaths(dialogs?.PickFolder(null) is { } path ? [path] : [], Current, ClientKey.FilesUploadFolder), () => CanCreate);
        CancelPending = Command(() =>
        {
            pending = null;
            RefreshActions();
        }, () => pending != null);
        PasteHere = Command(Paste, () => pending is { } p && CanCreate && Current.Account == p.Account);
        ActionEntry Entry(ClientKey label, string icon, AsyncRelayCommand command) => new(ClientText.Get(label), icon, command);
        bool CanShowHistory() => !All && Selected is [{ Item.IsFolder: false }];
        entries =
        [
            Entry(ClientKey.FilesOnline, "external", OpenOnline),
            Entry(ClientKey.FilesLink, "copy", Command(() => RunAction(new ItemLink(Current.Account, Selected.Select(x => x.Path).ToArray()), ClientKey.FilesLink), () => Bound)),
            Entry(ClientKey.FilesDownload, "save", Command(() => Download(null), () => Live)),
            Entry(ClientKey.Rename, "edit", RenameFile),
            Entry(ClientKey.FilesMove, nameof(ClientKey.FilterMove), Command(() => PickDestination(false), () => Bound)),
            Entry(ClientKey.Copy, "copy", Command(() => PickDestination(true), () => Bound)),
            Entry(ClientKey.FilesDelete, "delete", DeleteFiles),
            Entry(ClientKey.FilesRestore, "history", Command(() => Restore(null), () => Deleted)),
            Entry(ClientKey.FilesVersions, "history", Command(History, CanShowHistory)),
            Entry(ClientKey.FilesSearchActivity, "activity", Command(() => {
                Pressed(nameof(ClientKey.FilesSearchActivity));
                SearchActivity?.Invoke(Selected.Single().Name);
            }, CanShowHistory)),
            Entry(ClientKey.FilesDeletedWebsite, "external", Command(() => external.OpenLink(DropboxFolderLink.Deleted), () => Deleted)),
            Entry(ClientKey.FilesPreview, "file", Preview),
        ];
        NewFolder = Command(CreateChild, () => CanCreate && PathNames.IsSingleSegment(ChildName));
    }

    private void RefreshActions()
    {
        foreach (var entry in entries) entry.Command.RaiseCanExecuteChanged();
        PasteHere.RaiseCanExecuteChanged();
        CancelPending.RaiseCanExecuteChanged();
        UploadPicker.RaiseCanExecuteChanged();
        UploadFolder.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(RowActions));
        OnPropertyChanged(nameof(PendingCaption));
        OnPropertyChanged(nameof(PasteLabel));
    }

    /// <summary>Label for the pending copy or move command.</summary>
    public string PasteLabel => ClientText.Get(pending?.Copy == true ? ClientKey.FilesCopyHere : ClientKey.FilesMoveHere);

    private void PickDestination(bool copy)
    {
        pending = (Current.Account, Operands(), copy);
        RefreshActions();
    }

    private async Task CreateChild()
    {
        var location = Current;
        var name = ChildName;
        var reply = await host.Call(HostMethods.For<CreateFolder>(), new CreateFolder(location.Account, location.Path, name));
        if (!reply.IsOk())
        {
            ErrorMessage = HostOutcomeText.Display(reply);
            return;
        }
        if (Current != location) return;
        if (ChildName == name) ChildName = "";
        ShowChanges();
    }

    private async Task<LiveItem?> Parent(Location place)
    {
        if (folderIds.TryGetValue(place, out var id) && id != null) return new(place.Path, id);
        var reply = await host.Call(HostMethods.For<ItemStat>(), new ItemStat(place.Account, Path: place.Path));
        if (ApiExchange.Optional<ItemMetadata>(reply) is not { IsFolder: true } folder)
        {
            ErrorMessage = HostOutcomeText.Display(reply);
            return null;
        }
        return new(place.Path, folder.Id);
    }

    private async Task Rename()
    {
        var row = Selected.Single();
        var account = Current.Account;
        var source = Operands()[0];
        var leaf = dialogs?.FileName(row.Name);
        if (string.IsNullOrEmpty(leaf) || leaf == row.Name) return;
        if (!PathNames.IsSingleSegment(leaf))
        {
            ErrorMessage = RenameCheck.Local(leaf) ?? ClientText.Get(ClientKey.SyncSharkDidNotComplete);
            return;
        }
        if (await Parent(new(account, row.Parent)) is { } parent) await RunAction(new ItemMove(account, [new(source, parent, leaf)]), ClientKey.Rename);
    }

    private async Task Paste()
    {
        if (pending is not { } p) return;
        var place = Current;
        if (p.Items.Any(x => PathNames.Same(x.Path, place.Path) || PathNames.RelativeUnderDropboxRoot(x.Path, place.Path) != null))
        {
            ErrorMessage = ClientText.Get(ClientKey.SyncSharkDidNotComplete);
            return;
        }
        var moves = p.Items.Where(x => !PathNames.Same(PathNames.Parent(x.Path), place.Path)).ToArray();
        if (moves.Length < p.Items.Length) ErrorMessage = ClientText.Format(ClientKey.FilesNoMove, p.Items.Length - moves.Length);
        if (moves.Length != 0 && await Parent(place) is { } parent)
            await RunAction(new ItemMove(p.Account, moves.Select(x => new MoveEntry(x, parent, PathNames.Name(x.Path))).ToArray(), p.Copy), p.Copy ? ClientKey.Copy : ClientKey.FilesMove);
        pending = null;
        RefreshActions();
    }

    internal Task UploadPaths(string[] paths, Location place, ClientKey label = ClientKey.FilesUpload) => paths.Length == 0 || place.Account.Length == 0 || Searching
        ? Task.CompletedTask
        : RunAction(new ItemUpload(place.Account, paths.Select(s =>
            new UploadEntry(s, PathNames.Child(place.Path, Path.GetFileName(Path.TrimEndingDirectorySeparator(s))))).ToArray()), label);

    private void ClearMedia()
    {
        Media.Clear();
        Versions.Clear();
    }

    private Task LoadPreview()
    {
        Pressed(nameof(ClientKey.FilesPreview));
        ClearMedia();
        return Media.Load(Current.Account, Selected.Single().Path);
    }

    private async Task History()
    {
        Pressed(nameof(ClientKey.FilesVersions));
        ClearMedia();
        if (await Versions.Read(Current.Account, Selected.Single().Path) is { } failure) ErrorMessage = failure;
    }

    private Task Download(string? rev) => dialogs?.PickFolder(null) is { } target
        ? RunAction(new ItemDownload(Current.Account, Selected.Select(r => new VersionItem(r.Path, rev)).ToArray(), target), ClientKey.FilesDownload)
        : Task.CompletedTask;

    private Task Restore(string? rev) => RunAction(new ItemRestore(Current.Account, Selected.Select(r => new VersionItem(r.Path, rev)).ToArray()), ClientKey.FilesRestore);
}
