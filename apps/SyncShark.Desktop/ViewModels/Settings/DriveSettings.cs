using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using SyncShark.Core.Contracts;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Edits only the selected connection; actual state comes from the normal host.</summary>
public sealed class DriveSettings : ViewModelBase
{
    private readonly IStructuredHost? host;
    private readonly ConnectionsViewModel? accounts;
    private readonly IDialogService? dialogs;
    /// <summary>Connects drive setup and status commands to the host and the account labels to the account switcher's names.</summary>
    public DriveSettings(IStructuredHost? host, ConnectionsViewModel? accounts = null, IDialogService? dialogs = null) {
        this.host=host; this.accounts=accounts; this.dialogs=dialogs;
        if(accounts!=null) accounts.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(ConnectionsViewModel.Names)) OnPropertyChanged(nameof(AccountNames)); };
        // The tab's own read passes its Loaded event; only a press of Refresh passes none.
        Refresh=Bind(opened=>{ if(opened==null) LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Refresh.ToString()); return Read(); },_=>true);
        Enable=Command(()=>Apply(true),()=>Settable);
        Disable=Command(()=>Apply(false),()=>Editable && Selected?.Preference!=null);
    }
    /// <summary>Refreshes account drive status.</summary>
    public AsyncRelayCommand Refresh {get;}
    /// <summary>Enables the selected account drive.</summary>
    public AsyncRelayCommand Enable {get;}
    /// <summary>Disables the selected account drive.</summary>
    public AsyncRelayCommand Disable {get;}
    /// <summary>Account drive states returned by the host.</summary>
    public DriveStateRow[] Accounts {get;private set;}=[];
    /// <summary>Readable account names keyed by connection id, from the account switcher's source.</summary>
    public IReadOnlyDictionary<string,string>? AccountNames => accounts?.Names;
    private DriveStateRow? selected;
    /// <summary>Account whose mount settings are being edited.</summary>
    public DriveStateRow? Selected { get=>selected; set {
        if(!SetProperty(ref selected,value)) return;
        Letters=Enumerable.Range('A','Z'-'A'+1).Select(i=>(char)i).Except(DriveInfo.GetDrives().Select(d=>char.ToUpperInvariant(d.Name[0]))).ToList();
        if(value is {Mounted:true,Preference:{} p} && !Letters.Contains(p.Letter)) Letters.Add(p.Letter);
        Letter=value?.Preference?.Letter ?? Letters.Cast<char?>().FirstOrDefault(); Title=value?.Preference?.Title ?? ClientText.Get(ClientKey.Dropbox);
        OnPropertyChanged(nameof(Letters)); OnPropertyChanged(nameof(Letter)); OnPropertyChanged(nameof(Title)); NotifyState();
    } }
    /// <summary>Drive letters available to the selected account.</summary>
    public List<char> Letters {get;private set;}=[];
    /// <summary>Volume letter to request for the account.</summary>
    public char? Letter {get;set;}
    /// <summary>Volume label to request for the account.</summary>
    public string Title {get;set;}=ClientText.Get(ClientKey.Dropbox);
    private string? progress;
    /// <summary>Keep the account and its inputs together until its change finishes.</summary>
    public bool Editable=>progress==null;
    /// <summary>The letter and the name are used when the drive is turned on, so they can be chosen only while it is off.</summary>
    public bool Settable=>Editable && Selected is {Preference:null};
    private void NotifyState() {
        OnPropertyChanged(nameof(Status)); OnPropertyChanged(nameof(Editable)); OnPropertyChanged(nameof(Settable));
        Enable.RaiseCanExecuteChanged(); Disable.RaiseCanExecuteChanged();
    }
    /// <summary>Displays progress, then the selected drive's error or mount state.</summary>
    public string Status=>progress ?? Selected?.Error ?? (Selected==null ? ClientText.Get(ClientKey.DriveNoAccount) : Selected.Mounted ? ClientText.Get(ClientKey.DriveMounted) : ClientText.Get(ClientKey.DriveNotMounted));
    private int changeVersion;
    internal async Task Read() {
        if(host==null) return;
        var version=changeVersion;
        var reply=await host.Call(HostMethods.DriveList,new Empty());
        if(version!=changeVersion) return;
        if(!reply.IsOk()) throw new IOException(HostOutcomeText.Display(reply));
        var rows=ApiExchange.Optional<DriveStateRow[]>(reply) ?? [];
        if(accounts!=null) foreach(var missing in rows.Select(a=>a.Account).Distinct().Where(a=>!accounts.Names.ContainsKey(a)).ToArray()) await accounts.LoadAccounts(missing);
        if(version!=changeVersion) return; // Names may have loaded across a completed drive change.
        SetRows(rows);
    }
    private void SetRows(DriveStateRow[] rows) {
        var id=Selected?.Account; Accounts=rows; OnPropertyChanged(nameof(Accounts));
        Selected=Accounts.FirstOrDefault(a=>a.Account==id) ?? Accounts.FirstOrDefault(); ClearError();
    }
    private async Task Apply(bool enable) {
        if(host==null || Selected==null) return;
        var pref=enable ? new DrivePreference(Letter ?? throw new IOException(ClientText.Get(ClientKey.DriveChooseUnused)),Title).Validate() : null;
        var account=Selected.Account;
        ClearError(); progress=ClientText.Get(enable ? ClientKey.DriveSettingUp : ClientKey.DriveTurningOff); NotifyState();
        try {
            ApiResult reply;
            do { reply=await host.Call(HostMethods.For<DriveSet>(),new DriveSet(account,pref)); }
            while (Selected?.Account == account && dialogs != null && HostOutcomeText.TryAgain(reply, dialogs) && Selected?.Account == account);
            changeVersion++;
            var failure=reply.IsOk() ? null : HostOutcomeText.Display(reply);
            if(ApiExchange.Optional<DriveStateRow>(reply) is {} row && row.Account==account)
                SetRows(Accounts.Select(a=>a.Account==account ? row : a).ToArray());
            else {
                try { await Read(); }
                catch(Exception ex) when(failure!=null) { failure+=Environment.NewLine+Report(ex); }
            }
            ErrorMessage=failure;
        } finally { progress=null; NotifyState(); }
    }
}
