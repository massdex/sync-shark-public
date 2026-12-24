using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using PairRules = SyncShark.Core.Contracts.PairRules;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>One of the open pair's own settings: it shows the pair's saved value, saves a change to that pair and reports a save failure on its row.</summary>
public sealed class PairPreference<T> : ViewModelBase where T : notnull
{
    private readonly AsyncRelayCommand save;
    private readonly Func<PairRules,T> read;
    private PairInfo? pair;
    internal PairPreference(IStructuredHost host, Services.IDialogService dialogs, Func<PairRules,T> read, Func<string,T,PairUpdate> update, IReadOnlyDictionary<T,string>? choices = null) {
        this.read=read; Choices=choices ?? new Dictionary<T,string>();
        save=Bind(async value=>{
            if(pair is not {} target || value is not T choice) return;
            ApiResult result;
            do { result=await host.Call(HostMethods.For<PairUpdate>(),update(target.Definition.Id,choice)); }
            while (pair?.Definition.Id == target.Definition.Id && HostOutcomeText.TryAgain(result, dialogs) &&
                pair?.Definition.Id == target.Definition.Id && EqualityComparer<T>.Default.Equals(Value,read(target.Definition.Rules)));
            // A reply for a pair that is no longer open belongs to neither this row nor its value.
            if(pair?.Definition.Id==target.Definition.Id) {
                ErrorMessage=result.IsOk()?null:HostOutcomeText.ForPair(target.Definition.Name,result);
                if(result.IsOk() && HostOutcomeText.Data<PairDef>(result) is {} saved) pair=pair with {Definition=saved};
            }
            OnPropertyChanged(nameof(Value));
        },value=>pair!=null && value is T);
        save.CanExecuteChanged+=(_,_)=>{OnPropertyChanged(nameof(Enabled));OnPropertyChanged(nameof(Value));};
    }
    /// <summary>The choices offered, with their labels; empty for an on/off setting.</summary>
    public IReadOnlyDictionary<T,string> Choices {get;}
    /// <summary>False with no open pair and while a save is in flight.</summary>
    public bool Enabled=>pair!=null && !save.IsExecuting;
    /// <summary>The open pair's saved value; setting another one saves it to the pair.</summary>
    public T Value {get=>pair is {} p ? read(p.Definition.Rules) : read(new([],[]));set {if(!EqualityComparer<T>.Default.Equals(value,Value))save.Execute(value);}}
    internal void Select(PairInfo? next) {
        if(next?.Definition.Id!=pair?.Definition.Id) ClearError();
        pair=next;OnPropertyChanged(nameof(Value));OnPropertyChanged(nameof(Enabled));
    }
}
