using PathNames = SyncShark.Core.Contracts.PathNames;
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
    private readonly PairOption all = new("",DesktopText.Get("ActivityAllPairs"),false);
    internal int? OperationCategory { get; set; }
    internal void SetHomeFilters(string show, string period, string? kind)
    {
        Show = show; Period = period; Search = string.Empty;
        OperationCategory = kind switch { "Upload" => 0, "Download" => 1, "Delete" => 2, "Move" => 3, _ => null };
    }
    private (string Key,bool Folder)? pathScope;
    internal int RetentionDays { get; set; } = global::SyncShark.Core.Contracts.SettingsParser.Load().LogRetentionDays;
    public string RetentionText => DesktopText.Format("ExplorerRetention",RetentionDays);
    private void SetPathScope(string path,bool folder)
    {
        pathScope=(PathNames.Key(path),folder);show="FileChanges";period=RetentionDays==30?"ThirtyDays":"Retention";
        search="";marker=before=detail=null;periodEnd=null;OperationCategory=null;
        foreach(var name in new[]{nameof(Show),nameof(Period),nameof(Search),nameof(Detail)}) OnPropertyChanged(name);
    }
    private PairOption? selectedPair;
    private string show="FileChanges", period="Today", search="";
    private RunLineRowViewModel? detail, before, marker;
    private DateTime? periodEnd;
    private bool more;
    private DateTime? previousDay;
    private CancellationTokenSource? pending;
    private IReadOnlyCollection<PairInfo> facts=[];
    internal Action<string>? OpenPair { get; set; }
    internal IExternalActions External { get; set; } = new WpfExternalActions();
    public RunsViewModel(IHostClient host,IUiDispatcher dispatcher,IStructuredHost commands,bool fixture=false)
    {
        this.host=host; gate=new(dispatcher); this.fixture=fixture;
        SyncNowCommand=Command(async()=>{if(SelectedPair is {} p && p!=all){ActionMessage=await SyncAll.SyncAllCoordinator.Repair(commands,p.PairId,p.Name); OnPropertyChanged(nameof(ActionMessage));}},()=>CanAct && SelectedPair!=null && SelectedPair!=all);
        Retry=Command(()=>Load(),()=>CanAct);
        Older=Command(()=>{if(more) before=Runs.Last(); else {periodEnd=previousDay?.AddDays(1);before=null;} return Load();},()=>CanAct && (more || marker==null && HasOlder));
        Reset=Command(()=>{OperationCategory=null;marker=null;before=null;periodEnd=null;return Load();},()=>CanAct);
    }
    public AsyncRelayCommand SyncNowCommand {get;}
    public AsyncRelayCommand Retry {get;}
    public AsyncRelayCommand Older {get;}
    public AsyncRelayCommand Reset {get;}
    public bool HasOlder {get;private set;}
    public bool CanAct {get;private set;}
    public bool Unavailable => !CanAct;
    public string? ActionMessage {get;private set;}
    public string? RunsEmptyState {get;private set;}
    public string PeriodText => marker!=null ? marker.PairName+" — "+marker.Line.Log : (periodEnd??DateTime.Today.AddDays(1)).AddDays(-Days).ToShortDateString()+" – "+(periodEnd??DateTime.Today.AddDays(1)).AddDays(-1).ToShortDateString();
    public IReadOnlyList<PairOption> PairOptions {get;private set;}=[];
    public IReadOnlyList<RunLineRowViewModel> Runs {get;private set;}=[];
    public PairOption? SelectedPair {get=>selectedPair;set{if(SetProperty(ref selectedPair,value)){pathScope=null;marker=null;Changed();SyncNowCommand.RaiseCanExecuteChanged();}}}
    public string Show {get=>show;set{if(value!=null && SetProperty(ref show,value))Changed();}}
    public string Period {get=>period;set{if(value!=null && SetProperty(ref period,value)){marker=null;Changed();}}}
    public string Search {get=>search;set{var scoped=pathScope!=null;pathScope=null;if(SetProperty(ref search,value??"") || scoped)Changed();}}
    private int Days => Period switch {"Retention"=>RetentionDays,"SevenDays"=>7,"ThirtyDays"=>30,_=>1};
    public RunLineRowViewModel? Detail {get=>detail;set=>SetProperty(ref detail,value);}
    private void Changed(){OperationCategory=null;before=null;periodEnd=null;_=Load();}
    public void SelectPair(string pairId){if(PairOptions.FirstOrDefault(p=>p.PairId==pairId) is {} p)SelectedPair=p;}
    internal Task ApplyPairsAsync(IReadOnlyCollection<PairInfo> pairs,bool usable,bool refresh=false,string? requestedPair=null, (string Path,bool Folder)? scope=null)
    {
        if (!usable) OperationCategory=null;
        var options=usable ? pairs.Select(p=>new PairOption(p.Definition.Id,p.Definition.Name,fixture)).Prepend(all).ToArray() : [];
        bool changed=CanAct!=usable || !facts.Select(p=>p.Definition.Id).SequenceEqual(pairs.Select(p=>p.Definition.Id));
        facts=pairs;CanAct=usable;OnPropertyChanged(nameof(CanAct));OnPropertyChanged(nameof(Unavailable));
        if(!PairOptions.SequenceEqual(options)){PairOptions=options;OnPropertyChanged(nameof(PairOptions));}
        var pair=options.FirstOrDefault(p=>p.PairId==(requestedPair??selectedPair?.PairId))??options.FirstOrDefault();
        if(pair!=selectedPair){pathScope=null;selectedPair=pair;marker=null;before=null;periodEnd=null;changed=true;OnPropertyChanged(nameof(SelectedPair));}
        if(scope is {} target)SetPathScope(target.Path,target.Folder);
        SyncNowCommand.RaiseCanExecuteChanged();Retry.RaiseCanExecuteChanged();Reset.RaiseCanExecuteChanged();
        return changed || refresh ? Load() : Task.CompletedTask;
    }
    // Stable across rescans, including simultaneous events in different logs.
    internal static readonly int DisplayLimit = global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize;
    internal static int Order(RunLine a,RunLine b){var n=Nullable.Compare(b.At,a.At);if(n==0)n=string.CompareOrdinal(a.Pair,b.Pair);if(n==0)n=string.CompareOrdinal(a.Log,b.Log);return n!=0?n:b.Sequence.CompareTo(a.Sequence);}
    private async Task Load()
    {
        var generation=gate.Advance();pending?.Cancel();using var scope=new CancellationTokenSource();pending=scope;
        var span=marker;var end=periodEnd??DateTime.Today.AddDays(1);var start=end.AddDays(-Days);var cursor=before?.Line;
        var pairs=PairOptions.Where(p=>p!=all && (span!=null?p.PairId==span.Line.Pair:selectedPair==all || p==selectedPair)).ToArray();
        DateTime? previous=null;bool failed=false,overflow=false;var rows=new SortedSet<RunLineRowViewModel>(Comparer<RunLineRowViewModel>.Create((a,b)=>Order(a.Line,b.Line)));
        ClearError();if(span!=null) detail=span; Runs=[]; if(!CanAct) detail=null; RunsEmptyState=CanAct?DesktopText.Get("ActivityReading"):null;more=HasOlder=false;Publish();
        try {
            foreach(var pair in pairs){
                async Task Read(string log){
                    var starts=new Dictionary<string,long>(StringComparer.Ordinal);bool inside=false,closed=false;
                    await gate.ReadHistoryAsync(host,generation,new(pair.PairId,log,ShowFiles:true),(result,items)=>{
                        failed|=!result.IsOk();foreach(var line in items){
                            var row=new RunLineRowViewModel(line,pair);
                            if(row.IsMarker){
                                if(line.Event.Outcome==LogLine.InProgressOutcome)starts[line.Event.Path]=line.Sequence;
                                if(starts.TryGetValue(line.Event.Path,out var first))row.RepairStart=first;
                                if(line.Event.Outcome==LogLine.EndedOutcome)starts.Remove(line.Event.Path);
                            }
                            if(span!=null){
                                if(row.IsMarker && line.Event.Path==span.Line.Event.Path){
                                    if(line.Sequence==span.RepairStart)inside=true;
                                    else if(inside && line.Event.Outcome==LogLine.InProgressOutcome)closed=true;
                                }
                                if(!inside || closed)continue;
                                if(row.IsMarker && row.RepairStart==span.RepairStart && line.Event.Outcome==LogLine.EndedOutcome)closed=true;
                            }
                            else if(line.At?.LocalDateTime<start){var day=line.At.Value.LocalDateTime.Date;if(previous==null || day>previous)previous=day;continue;}else if(line.At?.LocalDateTime>=end)continue;
                            if((show=="FileChanges" && !line.IsPerFile)||(show=="SyncLog" && line.IsPerFile) || cursor!=null && Order(line,cursor)<=0)continue;
                            if(OperationCategory is int category && (line.At == null || Home.HomeViewModel.Category(line.Event) != category))continue;
                            if(pathScope is {} filter){var key=PathNames.Key(line.Event.Path);if(!(filter.Folder?PathNames.IsSelfOrUnderKey(key,filter.Key):PathNames.Same(key,filter.Key)))continue;}
                            if(search.Length!=0 && !line.Text.Contains(search,StringComparison.CurrentCultureIgnoreCase) && !pair.Name.Contains(search,StringComparison.CurrentCultureIgnoreCase) && !line.Event.Kind.ToString().Contains(search,StringComparison.CurrentCultureIgnoreCase))continue;
                            rows.Add(row);if(rows.Count>DisplayLimit){rows.Remove(rows.Max!);overflow=true;}
                            if(rows.Contains(row)) { if(row.RepairStart!=null && span==null) row.PrimaryCommand=Command(()=>{marker=row;before=null;return Load();});row.OpenPairCommand=Command(()=>OpenPair?.Invoke(row.Line.Pair!),()=>OpenPair!=null);if(row.Line.Event.Path.Length!=0)row.OpenPathCommand=Command(()=>External.CopyText(row.Line.Event.Path)); }
                        }
                        if(items.Count!=0) { Runs=rows.ToArray(); OnPropertyChanged(nameof(Runs)); }
                    },scope.Token);
                }
                if(span!=null){await Read(span.Line.Log!);continue;}
                string? after=null;
                do {scope.Token.ThrowIfCancellationRequested();var result=await host.ListLogsAsync(new(pair.PairId,after),scope.Token);
                    if(!result.IsOk() || HostOutcomeText.Data<Page<RunInfo>>(result) is not {} page){failed=true;break;}
                    if(after==null && page.Items.Count==0 && !facts.Any(p=>p.Definition.Id==pair.PairId && p.HistoryReadable))failed=true;
                    foreach(var log in page.Items){scope.Token.ThrowIfCancellationRequested();await Read(log.Log);}
                    if(page.Next!=null && string.CompareOrdinal(page.Next,after)<=0){failed=true;break;}after=page.Next;
                }while(after!=null);
            }
        }catch(OperationCanceledException) when(scope.IsCancellationRequested){return;}catch(Exception ex){if(gate.IsCurrent(generation))ErrorMessage=ex.Message;failed=true;}
        finally{if(pending==scope)pending=null;}
        gate.Apply(generation,rows,result=>{
            Runs=result.ToArray(); if(span==null && detail!=null) detail=Runs.FirstOrDefault(r=>Order(r.Line,detail.Line)==0);more=overflow;previousDay=previous;HasOlder=previous.HasValue;RunsEmptyState=failed?DesktopText.Get("ActivityUnreadable"):Runs.Count==0 && CanAct?DesktopText.Get("ActivityNoMatch"):null;Publish();});
    }
    private void Publish(){OnPropertyChanged(nameof(Runs));OnPropertyChanged(nameof(Detail));OnPropertyChanged(nameof(PeriodText));OnPropertyChanged(nameof(RunsEmptyState));Older.RaiseCanExecuteChanged();}
    public void Dispose(){gate.Advance();pending?.Cancel();}
}
