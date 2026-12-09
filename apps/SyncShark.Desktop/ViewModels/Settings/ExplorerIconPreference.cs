using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>The Explorer icon setting uses the open pair and reports save failures inline.</summary>
public sealed class ExplorerIconPreference : ViewModelBase
{
    private readonly AsyncRelayCommand save;
    private PairInfo? pair;
    internal ExplorerIconPreference(IStructuredHost host) {
        save=Bind(async value=>{
            if(pair is not {} target || value is not bool choice) return;
            var result=await host.Call(HostMethods.For<PairUpdate>(),new PairUpdate(target.Definition.Id,DropboxIcon:choice));
            if(pair?.Definition.Id!=target.Definition.Id) return;
            ErrorMessage=result.IsOk()?null:HostOutcomeText.ForPair(target.Definition.Name,result);
            if(result.IsOk() && HostOutcomeText.Data<PairDef>(result) is {} saved) pair=pair with {Definition=saved};
        },value=>pair!=null && value is bool);
        save.CanExecuteChanged+=(_,_)=>{OnPropertyChanged(nameof(Enabled));OnPropertyChanged(nameof(Value));};
    }
    public IReadOnlyDictionary<bool,string> Choices {get;}=new Dictionary<bool,string> { [false]=DesktopText.Get("AppName"), [true]=DesktopText.Get("Dropbox") };
    public bool Enabled=>pair!=null && !save.IsExecuting;
    public bool Value {get=>pair?.Definition.Rules.DropboxIcon==true;set {if(value!=Value)save.Execute(value);}}
    internal void Select(PairInfo? next) {
        if(next?.Definition.Id!=pair?.Definition.Id) ClearError();
        pair=next;OnPropertyChanged(nameof(Value));OnPropertyChanged(nameof(Enabled));
    }
}
