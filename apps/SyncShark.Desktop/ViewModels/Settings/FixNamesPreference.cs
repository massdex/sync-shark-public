using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>The open pair's "Rename in Dropbox automatically" choice: as in Settings, on or off; save failures show inline.</summary>
public sealed class FixNamesPreference : ViewModelBase
{
    private readonly AsyncRelayCommand save;
    private PairInfo? pair;
    internal FixNamesPreference(IStructuredHost host) {
        save=Bind(async value=>{
            if(pair is not {} target || value is not string choice) return;
            var result=await host.Call(HostMethods.For<PairUpdate>(),new PairUpdate(target.Definition.Id,FixWindowsNames:choice));
            if(pair?.Definition.Id!=target.Definition.Id) return;
            ErrorMessage=result.IsOk()?null:HostOutcomeText.ForPair(target.Definition.Name,result);
            if(result.IsOk() && HostOutcomeText.Data<PairDef>(result) is {} saved) pair=pair with {Definition=saved};
            OnPropertyChanged(nameof(Value));
        },value=>pair!=null && value is string);
        save.CanExecuteChanged+=(_,_)=>{OnPropertyChanged(nameof(Enabled));OnPropertyChanged(nameof(Value));};
    }
    public IReadOnlyDictionary<string,string> Choices {get;}=new Dictionary<string,string> {
        [PairUpdate.AsApp]=DesktopText.Get("FixNamesAsApp"), [PairUpdate.On]=DesktopText.Get("FixNamesOn"), [PairUpdate.Off]=DesktopText.Get("FixNamesOff") };
    public bool Enabled=>pair!=null && !save.IsExecuting;
    public string Value {
        get=>pair?.Definition.Rules.FixWindowsNames switch { true=>PairUpdate.On, false=>PairUpdate.Off, null=>PairUpdate.AsApp };
        set {if(value!=Value)save.Execute(value);}
    }
    internal void Select(PairInfo? next) {
        if(next?.Definition.Id!=pair?.Definition.Id) ClearError();
        pair=next;OnPropertyChanged(nameof(Value));OnPropertyChanged(nameof(Enabled));
    }
}
