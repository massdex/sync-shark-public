using System.Collections.ObjectModel;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Add pair: the fields, the connected-account choice and the host's outcomes (design section 4).</summary>
public sealed class AddPairViewModel : ViewModelBase
{
    private readonly IStructuredHost released;
    private readonly Connections.ConnectionsViewModel connections;
    private readonly IDialogService _dialogs;
    private string _nameText = string.Empty;
    private string _localRoot = string.Empty;
    private string _dropboxPath = string.Empty;
    private string? _selectedAccount;
    private FirstSyncOption _selectedFirstSync;
    private string? _refusalMessage;
    private bool _hasAccounts;
    private string? _accountsError;
    private bool _created;
    private string? _createdPairId;

    /// <summary>Creates the dialog's view model.</summary>
    public AddPairViewModel(IStructuredHost host, IDialogService dialogs, Connections.ConnectionsViewModel? accounts = null)
    {
        released = host; connections = accounts ?? new(host, new WpfExternalActions());
        _dialogs = dialogs;
        Accounts = [];
        _selectedFirstSync = FirstSyncOptions[0];
        ConnectAccount = Command(async () => { var reply = await connections.ConnectAccount(); RefusalMessage = HostOutcomeText.Display(reply); if (reply.IsOk()) { await Load(); SelectedAccount = HostOutcomeText.Data<AccountId>(reply)?.Id; } });
        BrowseLocalCommand = Command(BrowseLocal);
        CreateCommand = Command(Create);
        CancelCommand = Command(() => { if (TryClose()) CloseRequested?.Invoke(); });
    }

    /// <summary>Raised when the dialog should close.</summary>
    public event Action? CloseRequested;

    /// <summary>The pair name.</summary>
    public string NameText
    {
        get => _nameText;
        set => SetProperty(ref _nameText, value);
    }

    /// <summary>The local folder chosen with the Windows picker.</summary>
    public string LocalRoot
    {
        get => _localRoot;
        set => SetProperty(ref _localRoot, value);
    }

    /// <summary>The Dropbox folder typed as a path starting with /.</summary>
    public string DropboxPath
    {
        get => _dropboxPath;
        set => SetProperty(ref _dropboxPath, value);
    }

    /// <summary>The connected accounts the host reported.</summary>
    public ObservableCollection<string> Accounts { get; }
    /// <summary>Account labels for the selector; selection remains the connection ID.</summary>
    public IEnumerable<KeyValuePair<string,string>> AccountOptions => connections.Options;

    /// <summary>The chosen account.</summary>
    public string? SelectedAccount
    {
        get => _selectedAccount;
        set => SetProperty(ref _selectedAccount, value);
    }

    /// <summary>The three first-sync choices.</summary>
    public IReadOnlyList<FirstSyncOption> FirstSyncOptions => FirstSyncOption.Choices;

    /// <summary>The chosen first-sync rule; Newest wins by default.</summary>
    public FirstSyncOption SelectedFirstSync
    {
        get => _selectedFirstSync;
        set => SetProperty(ref _selectedFirstSync, value);
    }

    /// <summary>Whether the host has at least one connected account.</summary>
    public bool HasAccounts
    {
        get => _hasAccounts;
        private set => SetProperty(ref _hasAccounts, value);
    }

    /// <summary>Why the account list could not be read, or null.</summary>
    public string? AccountsError
    {
        get => _accountsError;
        private set
        {
            if (SetProperty(ref _accountsError, value))
            {
                OnPropertyChanged(nameof(HasAccountsError));
            }
        }
    }

    /// <summary>Whether the account list failed.</summary>
    public bool HasAccountsError => !string.IsNullOrEmpty(_accountsError);

    /// <summary>The host's refusal or another sentence shown in the dialog.</summary>
    public string? RefusalMessage
    {
        get => _refusalMessage;
        private set
        {
            if (SetProperty(ref _refusalMessage, value))
            {
                OnPropertyChanged(nameof(HasRefusal));
            }
        }
    }

    /// <summary>Whether a refusal sentence is shown.</summary>
    public bool HasRefusal => !string.IsNullOrEmpty(_refusalMessage);

    /// <summary>Whether the host created the pair.</summary>
    public bool Created
    {
        get => _created;
        private set => SetProperty(ref _created, value);
    }

    /// <summary>The new pair's identity, or null when it was not created.</summary>
    public string? CreatedPairId
    {
        get => _createdPairId;
        private set => SetProperty(ref _createdPairId, value);
    }

    /// <summary>Opens the Windows folder picker for the local folder.</summary>
    public AsyncRelayCommand ConnectAccount { get; }

    /// <summary>Opens the PC folder picker for the new pair's local root.</summary>
    public AsyncRelayCommand BrowseLocalCommand { get; }

    /// <summary>Sends one create-pair request (never resent).</summary>
    public AsyncRelayCommand CreateCommand { get; }
    public AsyncRelayCommand CancelCommand { get; }

    /// <summary>Whether the dialog may close now; a create in flight keeps it open.</summary>
    public bool TryClose()
    {
        return !CreateCommand.IsExecuting;
    }

    /// <summary>Reads the connected accounts.</summary>
    public async Task Load()
    {
        Accounts.Clear(); AccountsError=released.UnavailableReason; if(AccountsError!=null) { HasAccounts=false; SelectedAccount=null; return; }
        await connections.LoadAccounts();
        foreach (var id in connections.Ids) Accounts.Add(id);
        OnPropertyChanged(nameof(AccountOptions));
        HasAccounts = Accounts.Count != 0;
        SelectedAccount = Accounts.FirstOrDefault();
    }

    private (string,string,string,string?,FirstSyncOption) Clean;
    private (string,string,string,string?,FirstSyncOption) Fields => (NameText,LocalRoot,DropboxPath,SelectedAccount,SelectedFirstSync);
    internal void MarkClean() => Clean=Fields;
    internal bool IsDirty => Fields!=Clean;

    private void BrowseLocal()
    {
        var folder = _dialogs.PickFolder(LocalRoot);
        if (!string.IsNullOrEmpty(folder))
        {
            LocalRoot = folder;
        }
    }

    private async Task Create()
    {
        ClearError();
        RefusalMessage = null;
        if (string.IsNullOrWhiteSpace(NameText) || !Path.IsPathFullyQualified(LocalRoot) || !Directory.Exists(LocalRoot) || !DropboxPath.StartsWith('/') || SelectedAccount == null) { RefusalMessage = DesktopText.Get("InvalidPairFields"); return; }
        var policy = SelectedFirstSync.Rule switch {FirstSyncRule.ThisPcWins=>"pc",FirstSyncRule.DropboxWins=>"dropbox",_=>"newest"};
        var message = string.Join(Environment.NewLine, NameText, LocalRoot, DropboxPath, DesktopText.AccountLabel(connections.Names,SelectedAccount), SelectedFirstSync.Text);
        if (!_dialogs.Confirm(new(DesktopText.Get("AddPair"),message,DesktopText.Get("CreatePair"),DesktopText.Get("Cancel"),false))) return;
        var request=new AddPair(NameText,LocalRoot,DropboxPath,SelectedAccount,policy);
        var reply = await released.Call("pair.add",request);
        RefusalMessage = HostOutcomeText.ForPair(request.Name,reply);
        if (reply.IsOk()) { Created = true; CreatedPairId = HostOutcomeText.Data<PairDef>(reply)?.Id; CloseRequested?.Invoke(); }
    }
}
