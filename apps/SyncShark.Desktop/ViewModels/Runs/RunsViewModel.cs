using System.Collections.ObjectModel;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>Search retained host pages; keep only the newest matching display page.</summary>
public sealed class RunsViewModel : ViewModelBase, IDisposable
{
    private readonly IHostClient host;
    private readonly FreshnessGate gate;
    private readonly bool fixture;
    private int? operationCategory;
    internal int? OperationCategory
    {
        get => operationCategory;
        set { if (operationCategory != value) { operationCategory = value; OnPropertyChanged(nameof(FilterActive)); } }
    }
    /// <summary>Takes Home's filters all at once and stops the current read; the navigation that follows reads once with them.</summary>
    internal void SetHomeFilters(string show, string period, int? category)
    {
        StopHistory(); Choices.Clear();
        this.show = show; this.period = period; search = ""; pathScope = null; marker = null; lastDay = null; operationCategory = category;
        foreach (var name in new[] { nameof(Show), nameof(Period), nameof(Search), nameof(ScopeText), nameof(FilterActive) }) OnPropertyChanged(name);
    }
    private HistoryPath? pathScope;
    /// <summary>The current Explorer selection, as shown in the history filter.</summary>
    public string? ScopeText => pathScope is {} s ? DesktopText.Format(s.Folder ? "ActivityFolderScope" : "ActivityFileScope",s.Path) : null;
    internal int RetentionDays { get; set; } = global::SyncShark.Core.Contracts.SettingsParser.Load().LogRetentionDays;
    public string RetentionText => DesktopText.Format("ExplorerRetention",RetentionDays);
    private void SetPathScope(string path,bool folder)
    {
        Choices.Clear();pathScope=new(path,folder);show=ActivityFilter.DefaultShow;period=RetentionDays==ActivityFilter.Days(ActivityFilter.ThirtyDays)?ActivityFilter.ThirtyDays:ActivityFilter.Retention;
        search="";marker=detail=null;lastDay=null;OperationCategory=null;
        foreach(var name in new[]{nameof(Show),nameof(Period),nameof(Search),nameof(Detail),nameof(ScopeText),nameof(FilterActive)}) OnPropertyChanged(name);
    }
    private PairOption? selectedPair;
    private string show=ActivityFilter.DefaultShow, period=ActivityFilter.DefaultPeriod, search="";
    private RunLineRowViewModel? detail, marker;
    private DateTime? lastDay;
    private DateTime readEnd;
    private bool more;
    private DateTime? previousDay;
    private CancellationTokenSource? pending;
    public bool Reading => pending != null;
    private IReadOnlyCollection<PairInfo> facts=[];
    internal Func<string,Task>? OpenPair { get; set; }
    internal IExternalActions External { get; set; } = new WpfExternalActions();
    public RunsViewModel(IHostClient host,IUiDispatcher dispatcher,IStructuredHost commands,bool fixture=false)
    {
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ErrorMessage)) OnPropertyChanged(nameof(HeaderStatus)); };
        this.host=host; gate=new(dispatcher); this.fixture=fixture;
        if(host is LiveHost live) live.FollowChanged+=NotifyFollowing;
        SyncNowCommand=Command(async()=>{if(SelectedPair is {} p && p!=PairOption.All){ActionMessage=await SyncAll.SyncAllCoordinator.Repair(commands,p.PairId,p.Name); OnPropertyChanged(nameof(ActionMessage));}},()=>CanAct && SelectedPair!=null && SelectedPair!=PairOption.All);
        Choices = new(Changed);
        ClearFilters=Command(()=>{Choices.Clear(); search=""; show=ActivityFilter.DefaultShow; period=ActivityFilter.DefaultPeriod; selectedPair=PairOptions.FirstOrDefault(); pathScope=null;marker=null;
            foreach(var name in new[]{nameof(Search),nameof(Show),nameof(Period),nameof(SelectedPair)}) OnPropertyChanged(name);
            SyncNowCommand.RaiseCanExecuteChanged(); Changed();});
        Retry=Command(()=>reader is {Fault:not null,ListingFailed:false} ? Continue(false,true) : Load(),()=>CanAct);
        Older=Command(()=>{if(more)return Continue(true);lastDay=previousDay;return Load();},()=>CanAct && (more || marker==null && HasOlder));
        Previous=Command(()=>{lastDay=previousDay;return Load();},()=>CanAct && marker==null && HasOlder);
        Reset=Command(()=>{OperationCategory=null;marker=null;lastDay=null;return Load();},()=>CanAct);
    }
    public AsyncRelayCommand SyncNowCommand {get;}
    public AsyncRelayCommand ClearFilters {get;}
    public AsyncRelayCommand Retry {get;}
    public AsyncRelayCommand Older {get;}
    /// <summary>Steps back to the previous day of activity when older history is available.</summary>
    public AsyncRelayCommand Previous {get;}
    /// <summary>The day the reader can step back to before the current view.</summary>
    public DateTime? PreviousDay=>previousDay;
    public AsyncRelayCommand Reset {get;}
    public bool HasOlder {get;private set;}
    public bool CanAct {get;private set;}
    public bool Unavailable => !CanAct;
    private EventHandler<LiveLinesEventArgs>? appendHandler;
    private bool visible=true;
    private string? followingPair;
    public bool Snapshot => !visible || appendHandler==null || host is LiveHost live && !live.FollowingHistory;
    public ActivityChoices Choices { get; }
    public bool FilterActive => Choices.Active || pathScope != null || Search.Length != 0 || OperationCategory != null || ActivityFilter.IsActive(Show, Period, SelectedPair?.PairId);
    public string? ReadError => ErrorMessage ?? (RunsEmptyState == ClientText.Get(ClientKey.ActivityUnreadable) ? RunsEmptyState : null);
    public string HeaderStatus => ReadError ?? FollowText;
    public string FollowText => Snapshot ? DesktopText.Get("ActivitySnapshot") : DesktopText.Format("ActivityFollowing",followingPair);
    private void NotifyFollowing(){OnPropertyChanged(nameof(Snapshot));OnPropertyChanged(nameof(FollowText));OnPropertyChanged(nameof(HeaderStatus));}
    internal void SetVisible(bool value){if(visible!=value){visible=value;Follow(value);}}
    private void Follow(bool enable){
        var handler=appendHandler;
        if(host is LiveHost live)live.Follow(live.History,enable && handler!=null ? e=>handler(live,e) : null);
        else if(enable)host.LiveLinesReceived+=handler;else host.LiveLinesReceived-=handler;
        NotifyFollowing();
    }
    private void StopHistory(){gate.Advance();pending?.Cancel();pending=null;Follow(false);appendHandler=null;NotifyFollowing();}
    public string? ActionMessage {get;private set;}
    public string? RunsEmptyState {get;private set;}
    public string PeriodText => marker!=null ? marker.PairName+": "+marker.Line.Log : Bounds.Since.ToShortDateString()+" – "+(lastDay??DateTime.Today).ToShortDateString();
    public IReadOnlyList<PairOption> PairOptions {get;private set;}=[];
    private readonly ObservableCollection<RunLineRowViewModel> rendered=[];
    public IReadOnlyList<RunLineRowViewModel> Runs=>rendered;
    public PairOption? SelectedPair {get=>selectedPair;set{if(SetProperty(ref selectedPair,value)){pathScope=null;marker=null;Changed();SyncNowCommand.RaiseCanExecuteChanged();}}}
    public string Show {get=>show;set{if(value!=null && SetProperty(ref show,value)){marker=null;Changed();}}}
    public string Period {get=>period;set{if(value!=null && SetProperty(ref period,value)){marker=null;Changed();}}}
    public string Search {get=>search;set{var scoped=pathScope!=null;pathScope=null;if(SetProperty(ref search,value??"") || scoped)Changed();}}
    private (DateTime Since, DateTime Until) Bounds => ActivityFilter.Bounds(lastDay??DateTime.Today, Period == ActivityFilter.Retention ? RetentionDays : ActivityFilter.Days(Period));
    public RunLineRowViewModel? Detail {get=>detail;set=>SetProperty(ref detail,value);}
    private void Changed(){OnPropertyChanged(nameof(ScopeText));OperationCategory=null;OnPropertyChanged(nameof(FilterActive));lastDay=null;_=Load();}
    public void SelectPair(string pairId){if(PairOptions.FirstOrDefault(p=>p.PairId==pairId) is {} p)SelectedPair=p;}
    internal Task ApplyPairsAsync(IReadOnlyCollection<PairInfo> pairs,bool usable,bool refresh=false,string? requestedPair=null, (string Path,bool Folder)? scope=null,bool keepRows=false)
    {
        if (!usable) OperationCategory=null;
        var options=usable ? pairs.Select(p=>new PairOption(p.Definition.Id,p.Definition.Name,fixture)).Prepend(PairOption.All).ToArray() : [];
        var rotations=pairs.Where(p=>facts.Any(f=>f.Definition.Id==p.Definition.Id && f.CurrentLog!=p.CurrentLog)).ToArray();
        bool changed=CanAct!=usable || usable && readEnd!=Bounds.Until || !facts.Select(p=>p.Definition.Id).SequenceEqual(pairs.Select(p=>p.Definition.Id));
        facts=pairs;CanAct=usable;OnPropertyChanged(nameof(CanAct));OnPropertyChanged(nameof(Unavailable));
        if(!PairOptions.SequenceEqual(options)){PairOptions=options;OnPropertyChanged(nameof(PairOptions));}
        var pair=options.FirstOrDefault(p=>p.PairId==(requestedPair??selectedPair?.PairId))??options.FirstOrDefault();
        if(pair!=selectedPair){
            // Only another pair resets the scope; the same pair under a new name keeps the shown run's events.
            if(pair?.PairId!=selectedPair?.PairId){pathScope=null;marker=null;lastDay=null;}
            selectedPair=pair;changed=true;
            foreach(var name in new[]{nameof(ScopeText),nameof(SelectedPair),nameof(FilterActive)}) OnPropertyChanged(name);
        }
        if(scope is {} target)SetPathScope(target.Path,target.Folder);
        SyncNowCommand.RaiseCanExecuteChanged();Retry.RaiseCanExecuteChanged();Reset.RaiseCanExecuteChanged();
        if(usable && reader!=null && marker!=null && scope==null && requestedPair==null && pairs.Any(p=>p.Definition.Id==marker.Line.Pair))return Task.CompletedTask;
        if(!changed && reader!=null && rotations.Length!=0 && scope==null){
            foreach(var p in rotations.Where(p=>SelectedPair==PairOption.All || SelectedPair?.PairId==p.Definition.Id)){
                foreach(var pos in reader.Positions.Where(x=>x.Pair==p.Definition.Id).ToArray())reader.Select(pos.Pair,pos.Log,p.Definition.Name,pos.Log==p.CurrentLog);
                if(p.CurrentLog is {} id) reader.Select(p.Definition.Id,id,p.Definition.Name,true);
            }
            return pending==null?Continue(false):Task.CompletedTask;
        }
        return changed || refresh && pending==null || scope!=null ? Load(keepRows && !changed) : Task.CompletedTask;
    }
    internal static readonly int DisplayLimit = global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize;
    private ActivityReader? reader;
    private bool browsingOlder;
    private async Task Load(bool keepRows=false)
    {
        StopHistory();browsingOlder=false; ClearError();
        using var scope=new CancellationTokenSource();pending=scope;var generation=gate.Generation;
        var (start,end)=Bounds;readEnd=end;var span=marker;
        var selected=facts.Where(p=>span!=null?p.Definition.Id==span.Line.Pair:selectedPair==PairOption.All || p.Definition.Id==selectedPair?.PairId);
        var next=reader=new(new(start,end,show,search,Choices.SelectedOperations,Choices.SelectedTypes,pathScope,OperationCategory,span?.Run,
            span?.Run?.Outcome is global::SyncShark.Cli.Shared.RunHistory.Running or global::SyncShark.Cli.Shared.RunHistory.Unexpected ? null : span?.Line.RecordEnd),
            DisplayLimit,DesktopText.Device,DesktopText.Bin,(q,ct)=>host.ReadLines(q,ct,_=>Task.FromResult(false)));
        if(!keepRows)rendered.Clear();more=HasOlder=false;RunsEmptyState=CanAct?ClientText.Get(ClientKey.ActivityReading):null;Publish();
        try {
            await next.Discover(selected,span?.Line.Log,host.ListLogsAsync,null,scope.Token);
            await next.Page(false,scope.Token,()=>gate.Apply(generation,next,Render));
        }catch(OperationCanceledException) when(scope.IsCancellationRequested){return;}catch(Exception ex){if(gate.IsCurrent(generation))ErrorMessage=ex.Message;}
        finally{if(pending==scope)pending=null;}
        await gate.FinishReadAsync(generation,()=>{Render(next);Arm(next,generation);});
    }
    private async Task Continue(bool older,bool retry=false){
        if(reader is not {} active || pending!=null)return;
        using var scope=new CancellationTokenSource();pending=scope;var generation=gate.Generation;
        if(older){browsingOlder=true;Follow(false);appendHandler=null;}if(retry)active.Retry();Publish();
        try{await active.Page(older,scope.Token,()=>gate.Apply(generation,active,Render));}catch(OperationCanceledException) when(scope.IsCancellationRequested){return;}
        catch(Exception ex){if(gate.IsCurrent(generation))ErrorMessage=ex.Message;}
        finally{if(pending==scope)pending=null;}
        await gate.FinishReadAsync(generation,()=>{Render(active);Arm(active,generation);});
    }
    private void Arm(ActivityReader active,long generation){
        Follow(false);appendHandler=null;
        if(!browsingOlder && marker==null && lastDay==null){
            var pos=active.Positions.FirstOrDefault(x=>facts.Any(p=>p.Definition.Id==x.Pair && p.CurrentLog==x.Log));
            if(pos!=null && !active.Closed(pos.Pair,pos.Log)){followingPair=PairOptions.First(p=>p.PairId==pos.Pair).Name;
                appendHandler=(_,e)=>{if(e.RunId==pos.Log)gate.Apply(generation,e,a=>{
                    if(a.Closed){active.Close(pos.Pair,pos.Log);Follow(false);appendHandler=null;NotifyFollowing();return;}
                    if(a.Error!=null)active.Failed(pos.Pair,pos.Log,a.Error);
                    active.Append(pos.Pair,pos.Log,a.Lines,a.Position??a.Lines.LastOrDefault()?.RecordEnd??pos.Forward);Render(active);
                    if(active.Rows.Count<DisplayLimit && active.OlderAvailable && pending==null) _=Continue(false);
                });};
                if(host is LiveHost live)live.History.Select(pos.Log,pos.Forward,0);
            }
        }
        Follow(visible);
    }
    private void Render(ActivityReader active){
        var prior=Detail;DateTime? day=null;
        var pairs=PairOptions.ToDictionary(p=>p.PairId);
        var definitions=facts.ToDictionary(p=>p.Definition.Id,p=>p.Definition);
        var current=active.Rows.ToDictionary(r=>r.Line);
        // A reordered line can leave its old copy beyond the rebuilt prefix.
        for(int i=rendered.Count-1;i>=0;i--){
            var old=rendered[i];
            if(!current.TryGetValue(old.Line,out var row) || old.Run!=row.Run || old.PairName!=pairs[old.Line.Pair!].Name)rendered.RemoveAt(i);
        }
        for(int i=0;i<active.Rows.Count;i++){
            var r=active.Rows[i];
            RunLineRowViewModel vm;
            bool kept=i<rendered.Count && rendered[i].Line==r.Line;
            if(kept)vm=rendered[i];
            else{
                var pair=pairs[r.Line.Pair!];
                vm=new(r.Line,pair,r.Run);if(r.Run!=null)vm.ShowEvents=Command(()=>ShowRunEvents(vm));vm.OpenPairCommand=Command(()=>OpenPair!(pair.PairId),()=>OpenPair!=null);
                vm.WithPathActions(definitions.GetValueOrDefault(pair.PairId),External);
            }
            vm.Heading=day!=vm.Day?vm.Day:null;day=vm.Day;
            if(!kept)rendered.Insert(i,vm);
        }
        while(rendered.Count>active.Rows.Count)rendered.RemoveAt(rendered.Count-1);
        if(marker!=null)Detail=marker;else if(prior!=null && !rendered.Contains(prior))Detail=null;
        previousDay=active.PreviousDay;HasOlder=previousDay.HasValue;more=active.OlderAvailable;
        RunsEmptyState=active.Fault!=null ?ClientText.Get(ClientKey.ActivityUnreadable):active.Searching?ClientText.Get(ClientKey.ActivityReading):Runs.Count==0 && CanAct?ClientText.Get(ClientKey.ActivityNoMatch):null;Publish();
    }
    private Task ShowRunEvents(RunLineRowViewModel row) {
        Choices.Clear();pathScope=null;OnPropertyChanged(nameof(ScopeText));marker=row;search="";show=ActivityFilter.AllActivity;OperationCategory=null;
        selectedPair=PairOptions.FirstOrDefault(p=>p.PairId==row.Line.Pair);
        OnPropertyChanged(nameof(FilterActive));OnPropertyChanged(nameof(Search));OnPropertyChanged(nameof(Show));OnPropertyChanged(nameof(SelectedPair));SyncNowCommand.RaiseCanExecuteChanged();
        return Load();
    }
    private void Publish(){OnPropertyChanged(nameof(Reading));OnPropertyChanged(nameof(Detail));OnPropertyChanged(nameof(PeriodText));OnPropertyChanged(nameof(RunsEmptyState));OnPropertyChanged(nameof(HeaderStatus));OnPropertyChanged(nameof(ReadError));OnPropertyChanged(nameof(PreviousDay));OnPropertyChanged(nameof(HasOlder));Older.RaiseCanExecuteChanged();Previous.RaiseCanExecuteChanged();}
    public void Dispose(){StopHistory();if(host is LiveHost live)live.FollowChanged-=NotifyFollowing;}
}
