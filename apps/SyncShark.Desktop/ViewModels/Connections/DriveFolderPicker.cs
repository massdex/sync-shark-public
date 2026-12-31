using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using LogFiles = SyncShark.Cli.Shared.LogFiles;
using Words = SyncShark.Core.Contracts.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>One account's temporary Drive choice. Only a complete listing can identify the current folder.</summary>
public sealed class DriveFolderPicker : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly Stack<FolderChild> parents = new();
    private CancellationTokenSource? active;
    private FolderChild? selected;
    private bool complete, closed;
    internal string Account { get; }
    /// <summary>The pair editor uses the tree's loading row; Accounts keeps its own feedback.</summary>
    public bool Loading => choose != null && active != null;
    private readonly Func<string, string, string, bool>? choose;
    internal DriveFolderPicker(IStructuredHost host, string account, Action close, Func<string, string, string, bool>? choose = null)
    {
        this.host = host;
        Account = account;
        this.choose = choose;
        Open = new(_ => { parents.Push(Current); Current = Selected!; return Load(ClientKey.OpenFolderAction); },
            _ => complete && Selected != null, e => Status = Report(e), restarts: true);
        Back = new(_ => { Current = parents.Pop(); return Load(ClientKey.FilesBack); },
            _ => parents.Count != 0, e => Status = Report(e), restarts: true);
        Refresh = Restarting(() => Load(ClientKey.Refresh, Selected?.Id));
        Choose = Command(() => {
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.ChooseAction));
            if (this.choose != null)
            {
                this.choose(Account, Current.Id!, Current.Name);
                return;
            }
            Status = ClientText.Format(ClientKey.ChosenFolder, Current.Name, Current.Id);
            OnPropertyChanged(nameof(FolderStatus));
        }, () => complete);
        Close = Command(() => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Cancel.ToString()); close(); }, () => !closed);
    }
    /// <summary>The root starts without an ID until the host resolves it.</summary>
    public FolderChild Current { get; private set; } = Root;
    private static readonly FolderChild Root = new(ClientText.Get(ClientKey.MyDrive), true, Id: "");
    /// <summary>Immediate children of the confirmed folder.</summary>
    public IReadOnlyList<FolderChild> Rows { get; private set; } = [];
    /// <summary>The child to open, not the folder chosen.</summary>
    public FolderChild? Selected { get => selected; set { if (SetProperty(ref selected, value)) Open.RaiseCanExecuteChanged(); } }
    /// <summary>Loading, failure or the unsaved choice.</summary>
    public string? Status { get; private set; }
    /// <summary>The message bound to the folder chooser.</summary>
    public string? FolderStatus => Loading ? null : Status;
    /// <summary>Descend into the selected folder.</summary>
    public AsyncRelayCommand Open { get; }
    /// <summary>List the previous folder again.</summary>
    public AsyncRelayCommand Back { get; }
    /// <summary>Replace the current list.</summary>
    public AsyncRelayCommand Refresh { get; }
    /// <summary>Choose the current folder for the draft or show its name in Accounts.</summary>
    public AsyncRelayCommand Choose { get; }
    /// <summary>Forget this account's choice.</summary>
    public AsyncRelayCommand Close { get; }
    internal void Cancel()
    {
        closed = true; complete = false; active?.Cancel(); Selected = null; Rows = []; Status = null; parents.Clear();
        Current = Root;
    }

    internal async Task Load(ClientKey action, string? keep = null)
    {
        if (closed) return;
        LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, action.ToString());
        complete = false; active?.Cancel(); using var read = new CancellationTokenSource(); active = read;
        var parent = Current.Id!;
        Rows = []; Selected = null; Status = ClientText.Get(ClientKey.OpeningFolder); Changed();
        try {
            var rows = new List<FolderChild>();
            var result = await host.Stream(new FolderChildren(null, null, "", true, Account, ParentId: parent), rows.AddRange, read.Token);
            if (read.IsCancellationRequested) return;
            if (!result.IsOk()) {
                Status = result.Status == ApiResult.Faults.Partial ? Words.Get(TextKey.FolderListIncomplete) : HostOutcomeText.Display(result with { Reason = null });
                return;
            }
            if (ApiExchange.Optional<FolderCursor>(result) is not { Cursor: null, Backoff: null, ParentId: {} id } ||
                string.IsNullOrWhiteSpace(id) || parent.Length != 0 && id != parent ||
                rows.Any(row => row is not { IsFolder: true, Name.Length: > 0 } || string.IsNullOrWhiteSpace(row.Id))) {
                Status = Words.Get(TextKey.FolderListIncomplete); return;
            }
            // The shared comparer breaks equal natural names by ordinal identity.
            rows.Sort((x,y) => FolderPicker.CompareRows((x,x.Id,""), (y,y.Id,""), null, false, ExplorerOrder.Names));
            Current = Current with { Id = id }; Rows = rows; complete = true; Status = null;
            OnPropertyChanged(nameof(Rows));
            if (keep != null) Selected = rows.Find(row => row.Id == keep);
        }
        catch (Exception e) when (e is not OutOfMemoryException) {
            if (!read.IsCancellationRequested) { Status = Report(e); }
        }
        finally { if (active == read) { active = null; if (!read.IsCancellationRequested) Changed(); } }
    }
    private void Changed()
    {
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(Loading));
        OnPropertyChanged(nameof(FolderStatus));
        if (!complete) OnPropertyChanged(nameof(Rows));
        Choose.RaiseCanExecuteChanged(); Back.RaiseCanExecuteChanged(); Open.RaiseCanExecuteChanged();
    }
}
