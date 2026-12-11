using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using SyncShark.Core.Contracts;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Edits only the selected connection; actual state and installation readiness come from the normal host.</summary>
public sealed class DriveSettings : ViewModelBase
{
    private readonly IStructuredHost? host;
    /// <summary>Connects drive setup and status commands to the host.</summary>
    public DriveSettings(IStructuredHost? host) {
        this.host=host; WinFspProject=Command(()=>WpfExternalActions.OpenLink("https://github.com/winfsp/winfsp")); Refresh=Command(Probe); Install=Command(InstallRuntime); Enable=Command(()=>Apply(true)); Disable=Command(()=>Apply(false));
    }
    /// <summary>Installs WinFsp and applies the selected drive when ready.</summary>
    public AsyncRelayCommand Install {get;}
    /// <summary>Whether the last probe found WinFsp missing.</summary>
    public bool NeedsInstall=>runtimeReady==false;
    private bool? runtimeReady;
    private async Task Probe() {
        runtimeReady=await DriveProgram.Run(InstallerNames.DriveProbe)==0; OnPropertyChanged(nameof(NeedsInstall)); OnPropertyChanged(nameof(Status)); await Read();
    }
    private async Task InstallRuntime() {
        var account=Selected?.Account; var letter=Letter; var title=Title;
        if(await DriveProgram.Run(InstallerNames.DriveInstall)!=0) throw new IOException(ClientText.Get(ClientKey.DriveNeedsInstall));
        await Probe();
        if(!NeedsInstall && account!=null && Selected?.Account==account && letter!=null) { Letter=letter; Title=title; await Apply(true); }
    }
    /// <summary>Opens the WinFsp project page.</summary>
    public AsyncRelayCommand WinFspProject {get;}
    /// <summary>Probes the runtime and refreshes account drive status.</summary>
    public AsyncRelayCommand Refresh {get;}
    /// <summary>Enables the selected account drive.</summary>
    public AsyncRelayCommand Enable {get;}
    /// <summary>Disables the selected account drive.</summary>
    public AsyncRelayCommand Disable {get;}
    /// <summary>Account drive states returned by the host.</summary>
    public DriveStateRow[] Accounts {get;private set;}=[];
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
    /// <summary>Displays the selected drive's error, mount state or setup requirement.</summary>
    public string Status=>Selected?.Error ?? (Selected==null ? ClientText.Get(ClientKey.DriveNoAccount) : Selected.Mounted ? ClientText.Get(ClientKey.DriveMounted) : NeedsInstall ? ClientText.Get(ClientKey.DriveNeedsInstall) : ClientText.Get(ClientKey.DriveNotMounted));
    private async Task Read() {
        if(host==null) return;
        var reply=await host.Call(HostMethods.DriveList,new Empty());
        if(!reply.IsOk()) throw new IOException(HostOutcomeText.Display(reply));
        var id=Selected?.Account; Accounts=HostOutcomeText.Data<DriveStateRow[]>(reply) ?? []; OnPropertyChanged(nameof(Accounts));
        Selected=Accounts.FirstOrDefault(a=>a.Account==id) ?? Accounts.FirstOrDefault(); ClearError();
    }
    private async Task Apply(bool enable) {
        if(host==null || Selected==null) return;
        var pref=enable ? new DrivePreference(Letter ?? throw new IOException(ClientText.Get(ClientKey.DriveChooseUnused)),Title).Validate() : null;
        var reply=await host.Call(HostMethods.For<DriveSet>(),new DriveSet(Selected.Account,pref));
        await Read(); if(!reply.IsOk()) throw new IOException(HostOutcomeText.Display(reply));
    }
}
