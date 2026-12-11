using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Edits only the selected connection; actual state comes from the normal host.</summary>
public sealed class DriveSettings : ViewModelBase
{
    private readonly IStructuredHost? host;
    private readonly ConnectionsViewModel? accounts;
    /// <summary>Connects drive setup and status commands to the host and the account labels to the account switcher's names.</summary>
    public DriveSettings(IStructuredHost? host, ConnectionsViewModel? accounts = null) {
        this.host=host; this.accounts=accounts;
        if(accounts!=null) accounts.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(ConnectionsViewModel.Names)) OnPropertyChanged(nameof(AccountNames)); };
        Refresh=Command(Read); Enable=Command(()=>Apply(true)); Disable=Command(()=>Apply(false));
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
        OnPropertyChanged(nameof(Letters)); OnPropertyChanged(nameof(Letter)); OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Status));
    } }
    /// <summary>Drive letters available to the selected account.</summary>
    public List<char> Letters {get;private set;}=[];
    /// <summary>Volume letter to request for the account.</summary>
    public char? Letter {get;set;}
    /// <summary>Volume label to request for the account.</summary>
    public string Title {get;set;}=ClientText.Get(ClientKey.Dropbox);
    /// <summary>Displays the selected drive's error or mount state.</summary>
    public string Status=>Selected?.Error ?? (Selected==null ? ClientText.Get(ClientKey.DriveNoAccount) : Selected.Mounted ? ClientText.Get(ClientKey.DriveMounted) : ClientText.Get(ClientKey.DriveNotMounted));
    internal async Task Read() {
        if(host==null) return;
        var reply=await host.Call(HostMethods.DriveList,new Empty());
        if(!reply.IsOk()) throw new IOException(HostOutcomeText.Display(reply));
        var rows=HostOutcomeText.Data<DriveStateRow[]>(reply) ?? [];
        if(accounts!=null) foreach(var missing in rows.Select(a=>a.Account).Distinct().Where(a=>!accounts.Names.ContainsKey(a)).ToArray()) await accounts.LoadAccounts(missing);
        var id=Selected?.Account; Accounts=rows; OnPropertyChanged(nameof(Accounts));
        Selected=Accounts.FirstOrDefault(a=>a.Account==id) ?? Accounts.FirstOrDefault(); ClearError();
    }
    private async Task Apply(bool enable) {
        if(host==null || Selected==null) return;
        var pref=enable ? new DrivePreference(Letter ?? throw new IOException(ClientText.Get(ClientKey.DriveChooseUnused)),Title).Validate() : null;
        var reply=await host.Call(HostMethods.For<DriveSet>(),new DriveSet(Selected.Account,pref));
        await Read(); if(!reply.IsOk()) throw new IOException(HostOutcomeText.Display(reply));
    }
}
