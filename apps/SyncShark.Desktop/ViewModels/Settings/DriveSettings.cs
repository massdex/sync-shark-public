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
    public DriveSettings(IStructuredHost? host) {
        this.host=host; WinFspProject=Command(()=>WpfExternalActions.OpenLink("https://github.com/winfsp/winfsp")); Refresh=Command(Read); Enable=Command(()=>Apply(true)); Disable=Command(()=>Apply(false));
        Install=Command(async ()=>{
            if(host==null || Selected==null || Selected.RuntimeReady) return;
            var account=Selected.Account; var choice=new DrivePreference(Letter ?? throw new IOException(ClientText.Get("DriveChooseLetter")),Title).Validate();
            await WinFspInstaller.Install(host.Pairs.Select(p=>p.Definition.LocalRoot),default);
            await Read(); if(Selected?.RuntimeReady!=true) throw new IOException(ClientText.Get("DriveRuntimeNotReady"));
            if(Selected.Account!=account) throw new IOException(ClientText.Get("DriveAccountChanged"));
            Letter=choice.Letter; Title=choice.Title; await Apply(true);
        });
    }
    public AsyncRelayCommand WinFspProject {get;}
    public AsyncRelayCommand Refresh {get;}
    public AsyncRelayCommand Enable {get;}
    public AsyncRelayCommand Disable {get;}
    public AsyncRelayCommand Install {get;}
    public DriveStateRow[] Accounts {get;private set;}=[];
    private DriveStateRow? selected;
    public DriveStateRow? Selected { get=>selected; set {
        if(!SetProperty(ref selected,value)) return;
        Letters=Enumerable.Range('A',26).Select(i=>(char)i).Except(DriveInfo.GetDrives().Select(d=>char.ToUpperInvariant(d.Name[0]))).ToList();
        if(value is {Mounted:true,Preference:{} p} && !Letters.Contains(p.Letter)) Letters.Add(p.Letter);
        Letter=value?.Preference?.Letter ?? Letters.Cast<char?>().FirstOrDefault(); Title=value?.Preference?.Title ?? ClientText.Get("Dropbox");
        OnPropertyChanged(nameof(Letters)); OnPropertyChanged(nameof(Letter)); OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Status)); OnPropertyChanged(nameof(NeedsInstall));
    } }
    public List<char> Letters {get;private set;}=[];
    public char? Letter {get;set;}
    public string Title {get;set;}=ClientText.Get("Dropbox");
    public bool NeedsInstall=>Selected is {RuntimeReady:false};
    public string Status=>Selected?.Error ?? (Selected==null ? ClientText.Get("DriveNoAccount") : Selected.Mounted ? ClientText.Get("DriveMounted") : NeedsInstall ? ClientText.Get("DriveNeedsInstall") : ClientText.Get("DriveNotMounted"));
    private async Task Read() {
        if(host==null) return;
        var reply=await host.Call("drive.list",new Empty());
        if(!reply.IsOk()) throw new IOException(HostOutcomeText.Display(reply));
        var id=Selected?.Account; Accounts=HostOutcomeText.Data<DriveStateRow[]>(reply) ?? []; OnPropertyChanged(nameof(Accounts));
        Selected=Accounts.FirstOrDefault(a=>a.Account==id) ?? Accounts.FirstOrDefault(); ClearError();
    }
    private async Task Apply(bool enable) {
        if(host==null || Selected==null) return;
        var pref=enable ? new DrivePreference(Letter ?? throw new IOException(ClientText.Get("DriveChooseUnused")),Title).Validate() : null;
        var reply=await host.Call("drive.set",new DriveSet(Selected.Account,pref));
        await Read(); if(!reply.IsOk()) throw new IOException(HostOutcomeText.Display(reply));
    }
}
