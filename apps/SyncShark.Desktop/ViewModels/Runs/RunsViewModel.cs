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
    private DateTime readEnd;
    private bool more;
    private DateTime? previousDay;
    private CancellationTokenSource? pending;
    internal bool Reading => pending != null;
    private IReadOnlyCollection<PairInfo> facts=[];
    internal Action<string>? OpenPair { get; set; }
    internal IExternalActions External { get; set; } = new WpfExternalActions();
    public RunsViewModel(IHostClient host,IUiDispatcher dispatcher,IStructuredHost commands,bool fixture=false)
    {
        this.host=host; gate=new(dispatcher); this.fixture=fixture;
        if(host is LiveHost live) live.FollowChanged+=NotifyFollowing;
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
    private EventHandler<LiveLinesEventArgs>? appendHandler;
    private bool visible=true;
    private string? followingPair;
    public bool Snapshot => !visible || appendHandler==null || host is LiveHost live && !live.FollowingHistory;
    public string FollowText => Snapshot ? DesktopText.Get("ActivitySnapshot") : DesktopText.Format("ActivityFollowing",followingPair);
    private void NotifyFollowing(){OnPropertyChanged(nameof(Snapshot));OnPropertyChanged(nameof(FollowText));}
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
    internal Task ApplyPairsAsync(IReadOnlyCollection<PairInfo> pairs,bool usable,bool refresh=false,string? requestedPair=null, (string Path,bool Folder)? scope=null,bool keepRows=false)
    {
        if (!usable) OperationCategory=null;
        var options=usable ? pairs.Select(p=>new PairOption(p.Definition.Id,p.Definition.Name,fixture)).Prepend(all).ToArray() : [];
        bool changed=CanAct!=usable || usable && readEnd!=(periodEnd??DateTime.Today.AddDays(1)) || !facts.Select(p=>(p.Definition.Id,p.CurrentLog)).SequenceEqual(pairs.Select(p=>(p.Definition.Id,p.CurrentLog)));
        facts=pairs;CanAct=usable;OnPropertyChanged(nameof(CanAct));OnPropertyChanged(nameof(Unavailable));
        if(!PairOptions.SequenceEqual(options)){PairOptions=options;OnPropertyChanged(nameof(PairOptions));}
        var pair=options.FirstOrDefault(p=>p.PairId==(requestedPair??selectedPair?.PairId))??options.FirstOrDefault();
        if(pair!=selectedPair){pathScope=null;selectedPair=pair;marker=null;before=null;periodEnd=null;changed=true;OnPropertyChanged(nameof(SelectedPair));}
        if(scope is {} target)SetPathScope(target.Path,target.Folder);
        SyncNowCommand.RaiseCanExecuteChanged();Retry.RaiseCanExecuteChanged();Reset.RaiseCanExecuteChanged();
        return changed || refresh ? Load(keepRows && !changed) : Task.CompletedTask;
    }
    // Stable across rescans, including simultaneous events in different logs.
    internal static readonly int DisplayLimit = global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize;
    internal static int Order(RunLine a,RunLine b){var n=Nullable.Compare(b.At,a.At);if(n==0)n=string.CompareOrdinal(a.Pair,b.Pair);if(n==0)n=string.CompareOrdinal(a.Log,b.Log);return n!=0?n:b.Sequence.CompareTo(a.Sequence);}
    private async Task Load(bool keepRows=false)
    {
        StopHistory();var generation=gate.Generation;using var scope=new CancellationTokenSource();pending=scope;
        var span=marker;var end=readEnd=periodEnd??DateTime.Today.AddDays(1);var start=end.AddDays(-Days);var cursor=before?.Line;
        var pairs=PairOptions.Where(p=>p!=all && (span!=null?p.PairId==span.Line.Pair:selectedPair==all || p==selectedPair)).ToArray();
        var current=span==null && cursor==null && periodEnd==null ? facts.FirstOrDefault(p=>p.CurrentLog!=null && pairs.Any(q=>q.PairId==p.Definition.Id))?.CurrentLog : null;
        DateTime? previous=null;
        void Earlier(DateTime? day){if(day.HasValue && (previous==null || day>previous)) previous=day;}
        bool failed=false,overflow=false;var rows=new SortedSet<RunLineRowViewModel>(Comparer<RunLineRowViewModel>.Create((a,b)=>Order(a.Line,b.Line)));
        ClearError();if(span!=null) detail=span; if(!keepRows) Runs=[]; if(!CanAct) detail=null; RunsEmptyState=CanAct?DesktopText.Get("ActivityReading"):null;more=HasOlder=false;Publish();
        try {
            foreach(var pair in pairs){
                async Task Read(string log){
                    bool inside=false,matched=false,closed=false;long windowOrdinal=0,ordinal=0;
                    void Accept(IReadOnlyList<RunLine> items){bool changed=false;foreach(var line in items){
                            ordinal=line.Sequence;
                            var row=new RunLineRowViewModel(line,pair);
                            var local=line.At?.LocalDateTime;
                            if(span!=null){
                                // A selected end can belong to a Repair started before the visible window.
                                if(closed) continue;
                                bool same=row.IsMarker && line.Event.Path==span.Line.Event.Path;
                                bool hit=local>=start && local<end && ++windowOrdinal==span.Line.Sequence;
                                if(same && line.Event.Outcome==LogLine.InProgressOutcome){
                                    if(matched){closed=true;continue;} rows.Clear();overflow=false;inside=true;
                                }
                                if(hit && same)matched=true;
                                if(!inside){if(hit)rows.Clear();continue;}
                                if(same && line.Event.Outcome==LogLine.EndedOutcome){inside=false;closed=matched;}
                            }
                            else if(local<start){Earlier(local.Value.Date);continue;}else if(local>=end)continue;
                            if((show=="FileChanges" && !line.IsPerFile)||(show=="SyncLog" && line.IsPerFile) || cursor!=null && Order(line,cursor)<=0)continue;
                            if(OperationCategory is int category && (line.At == null || Home.HomeViewModel.Category(line.Event) != category))continue;
                            if(pathScope is {} filter){var key=PathNames.Key(line.Event.Path);if(!(filter.Folder?PathNames.IsSelfOrUnderKey(key,filter.Key):PathNames.Same(key,filter.Key)))continue;}
                            if(search.Length!=0 && !line.Text.Contains(search,StringComparison.CurrentCultureIgnoreCase) && !pair.Name.Contains(search,StringComparison.CurrentCultureIgnoreCase) && !line.Event.Kind.ToString().Contains(search,StringComparison.CurrentCultureIgnoreCase))continue;
                            if(!rows.Add(row)) continue;if(rows.Count>DisplayLimit){rows.Remove(rows.Max!);overflow=true;}
                            if(rows.Contains(row)) { changed=true; if(row.IsMarker && span==null) row.PrimaryCommand=Command(()=>{marker=row;before=null;return Load();});row.OpenPairCommand=Command(()=>OpenPair?.Invoke(row.Line.Pair!),()=>OpenPair!=null);if(row.Line.Event.Path.Length!=0)row.OpenPathCommand=Command(()=>External.CopyText(row.Line.Event.Path)); }
                        }
                        if(changed && (span==null || matched)) { Runs=rows.ToArray(); OnPropertyChanged(nameof(Runs)); }
                    }
                    await gate.ReadHistoryAsync(host,generation,new(pair.PairId,log,ShowFiles:true,Since:span==null?start.ToUniversalTime():null,Until:span==null?end.ToUniversalTime():null),(result,items)=>{
                        failed|=!result.IsOk();var page=HostOutcomeText.Data<LinePage>(result);Earlier(page?.PreviousUtc?.LocalDateTime.Date);Accept(items);
                        if(log!=current || !result.IsOk() || page is not {Next:null}) return;
                        followingPair=pair.Name;
                        appendHandler=(_,e)=>{if(e.RunId==log)gate.Apply(generation,e,append=>{
                            failed|=append.Error!=null;Accept(append.Lines);more=overflow;Older.RaiseCanExecuteChanged();
                            if(failed || pending==null){RunsEmptyState=failed?DesktopText.Get("ActivityUnreadable"):Runs.Count==0?DesktopText.Get("ActivityNoMatch"):null;OnPropertyChanged(nameof(RunsEmptyState));}
                        });};
                        if(host is LiveHost live)live.History.Select(log,page.Position,ordinal);
                        Follow(visible);
                    },scope.Token);
                    if(span!=null && !matched){rows.Clear();overflow=false;}
                }
                if(span!=null){await Read(span.Line.Log!);continue;}
                string? after=null;
                do {scope.Token.ThrowIfCancellationRequested();var result=await host.ListLogsAsync(new(pair.PairId,after,start.ToUniversalTime()),scope.Token);
                    if(!result.IsOk() || HostOutcomeText.Data<Page<RunInfo>>(result) is not {} page){failed=true;break;}
                    if(after==null && page.Items.Count==0 && !facts.Any(p=>p.Definition.Id==pair.PairId && p.HistoryReadable))failed=true;
                    foreach(var log in page.Items){scope.Token.ThrowIfCancellationRequested();if(log.PreviousUtc is {} old)Earlier(old.LocalDateTime.Date);else await Read(log.Log);}
                    if(page.Next!=null && string.CompareOrdinal(page.Next,after)<=0){failed=true;break;}after=page.Next;
                }while(after!=null);
            }
        }catch(OperationCanceledException) when(scope.IsCancellationRequested){return;}catch(Exception ex){if(gate.IsCurrent(generation))ErrorMessage=ex.Message;failed=true;}
        finally{if(pending==scope)pending=null;}
        await gate.FinishReadAsync(generation,()=>{
            Runs=rows.ToArray(); if(span==null && detail!=null) detail=Runs.FirstOrDefault(r=>Order(r.Line,detail.Line)==0);more=overflow;previousDay=previous;HasOlder=previous.HasValue;RunsEmptyState=failed?DesktopText.Get("ActivityUnreadable"):Runs.Count==0 && CanAct?DesktopText.Get("ActivityNoMatch"):null;Publish();});
    }
    private void Publish(){OnPropertyChanged(nameof(Runs));OnPropertyChanged(nameof(Detail));OnPropertyChanged(nameof(PeriodText));OnPropertyChanged(nameof(RunsEmptyState));Older.RaiseCanExecuteChanged();}
    public void Dispose(){StopHistory();if(host is LiveHost live)live.FollowChanged-=NotifyFollowing;}
}
