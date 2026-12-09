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
    private readonly PairOption all = new("",DesktopText.Get("ActivityAllPairs"),false);
    private int? operationCategory;
    internal int? OperationCategory
    {
        get => operationCategory;
        set { if (operationCategory != value) { operationCategory = value; OnPropertyChanged(nameof(FilterActive)); } }
    }
    internal void SetHomeFilters(string show, string period, string? kind)
    {
        if (Choices.Active) { Choices.Clear(); OnPropertyChanged(nameof(FilterActive)); }
        Show = show; Period = period; Search = string.Empty;
        OperationCategory = kind switch { "Upload" => 0, "Download" => 1, "Delete" => 2, "Move" => 3, _ => null };
    }
    private HistoryPath? pathScope;
    /// <summary>The current Explorer selection, as shown in the history filter.</summary>
    public string? ScopeText => pathScope is {} s ? DesktopText.Format(s.Folder ? "ActivityFolderScope" : "ActivityFileScope",s.Path) : null;
    internal int RetentionDays { get; set; } = global::SyncShark.Core.Contracts.SettingsParser.Load().LogRetentionDays;
    public string RetentionText => DesktopText.Format("ExplorerRetention",RetentionDays);
    private void SetPathScope(string path,bool folder)
    {
        Choices.Clear();pathScope=new(path,folder);show=ActivityFilter.DefaultShow;period=RetentionDays==30?"ThirtyDays":"Retention";
        search="";marker=before=detail=null;periodEnd=null;OperationCategory=null;
        foreach(var name in new[]{nameof(Show),nameof(Period),nameof(Search),nameof(Detail),nameof(ScopeText),nameof(FilterActive)}) OnPropertyChanged(name);
    }
    private PairOption? selectedPair;
    private string show=ActivityFilter.DefaultShow, period=ActivityFilter.DefaultPeriod, search="";
    private RunLineRowViewModel? detail, before, marker;
    private DateTime? periodEnd;
    private DateTime readEnd;
    private bool more;
    private DateTime? previousDay;
    private CancellationTokenSource? pending;
    public bool Reading => pending != null;
    private IReadOnlyCollection<PairInfo> facts=[];
    internal Action<string>? OpenPair { get; set; }
    internal IExternalActions External { get; set; } = new WpfExternalActions();
    public RunsViewModel(IHostClient host,IUiDispatcher dispatcher,IStructuredHost commands,bool fixture=false)
    {
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ErrorMessage)) OnPropertyChanged(nameof(HeaderStatus)); };
        this.host=host; gate=new(dispatcher); this.fixture=fixture;
        if(host is LiveHost live) live.FollowChanged+=NotifyFollowing;
        SyncNowCommand=Command(async()=>{if(SelectedPair is {} p && p!=all){ActionMessage=await SyncAll.SyncAllCoordinator.Repair(commands,p.PairId,p.Name); OnPropertyChanged(nameof(ActionMessage));}},()=>CanAct && SelectedPair!=null && SelectedPair!=all);
        Choices = new(Changed);
        ClearFilters=Command(()=>{Choices.Clear(); search=""; show=ActivityFilter.DefaultShow; period=ActivityFilter.DefaultPeriod; selectedPair=PairOptions.FirstOrDefault(); pathScope=null;marker=null;
            foreach(var name in new[]{nameof(Search),nameof(Show),nameof(Period),nameof(SelectedPair)}) OnPropertyChanged(name);
            SyncNowCommand.RaiseCanExecuteChanged(); Changed();});
        Retry=Command(()=>Load(),()=>CanAct);
        Older=Command(()=>{if(more) before=Runs.Last(); else {periodEnd=previousDay?.AddDays(1);before=null;} return Load();},()=>CanAct && (more || marker==null && HasOlder));
        Reset=Command(()=>{OperationCategory=null;marker=null;before=null;periodEnd=null;return Load();},()=>CanAct);
    }
    public AsyncRelayCommand SyncNowCommand {get;}
    public AsyncRelayCommand ClearFilters {get;}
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
    public ActivityChoices Choices { get; }
    public bool FilterActive => Choices.Active || pathScope != null || Search.Length != 0 || OperationCategory != null || ActivityFilter.IsActive(Show, Period, SelectedPair?.PairId);
    public string? ReadError => ErrorMessage ?? (RunsEmptyState == DesktopText.Get("ActivityUnreadable") ? RunsEmptyState : null);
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
    public string PeriodText => marker!=null ? marker.PairName+": "+marker.Line.Log : (periodEnd??DateTime.Today.AddDays(1)).AddDays(-Days).ToShortDateString()+" – "+(periodEnd??DateTime.Today.AddDays(1)).AddDays(-1).ToShortDateString();
    public IReadOnlyList<PairOption> PairOptions {get;private set;}=[];
    public IReadOnlyList<RunLineRowViewModel> Runs {get;private set;}=[];
    public PairOption? SelectedPair {get=>selectedPair;set{if(SetProperty(ref selectedPair,value)){pathScope=null;marker=null;Changed();SyncNowCommand.RaiseCanExecuteChanged();}}}
    public string Show {get=>show;set{if(value!=null && SetProperty(ref show,value)){marker=null;Changed();}}}
    public string Period {get=>period;set{if(value!=null && SetProperty(ref period,value)){marker=null;Changed();}}}
    public string Search {get=>search;set{var scoped=pathScope!=null;pathScope=null;if(SetProperty(ref search,value??"") || scoped)Changed();}}
    private int Days => Period == "Retention" ? RetentionDays : ActivityFilter.Days(Period);
    public RunLineRowViewModel? Detail {get=>detail;set=>SetProperty(ref detail,value);}
    private void Changed(){OnPropertyChanged(nameof(ScopeText));OperationCategory=null;OnPropertyChanged(nameof(FilterActive));before=null;periodEnd=null;_=Load();}
    public void SelectPair(string pairId){if(PairOptions.FirstOrDefault(p=>p.PairId==pairId) is {} p)SelectedPair=p;}
    internal Task ApplyPairsAsync(IReadOnlyCollection<PairInfo> pairs,bool usable,bool refresh=false,string? requestedPair=null, (string Path,bool Folder)? scope=null,bool keepRows=false)
    {
        if (!usable) OperationCategory=null;
        var options=usable ? pairs.Select(p=>new PairOption(p.Definition.Id,p.Definition.Name,fixture)).Prepend(all).ToArray() : [];
        bool changed=CanAct!=usable || usable && readEnd!=(periodEnd??DateTime.Today.AddDays(1)) || !facts.Select(p=>(p.Definition.Id,p.CurrentLog)).SequenceEqual(pairs.Select(p=>(p.Definition.Id,p.CurrentLog)));
        facts=pairs;CanAct=usable;OnPropertyChanged(nameof(CanAct));OnPropertyChanged(nameof(Unavailable));
        if(!PairOptions.SequenceEqual(options)){PairOptions=options;OnPropertyChanged(nameof(PairOptions));}
        var pair=options.FirstOrDefault(p=>p.PairId==(requestedPair??selectedPair?.PairId))??options.FirstOrDefault();
        if(pair!=selectedPair){
            // Only another pair resets the scope; the same pair under a new name keeps the shown run's events.
            if(pair?.PairId!=selectedPair?.PairId){pathScope=null;marker=null;before=null;periodEnd=null;}
            selectedPair=pair;changed=true;
            foreach(var name in new[]{nameof(ScopeText),nameof(SelectedPair),nameof(FilterActive)}) OnPropertyChanged(name);
        }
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
        bool failed=false,overflow=false;var rows=new ObservableCollection<RunLineRowViewModel>();
        void ShowRows(){if(!ReferenceEquals(Runs,rows)){Runs=rows;OnPropertyChanged(nameof(Runs));}}
        ClearError();if(span!=null) detail=span; if(!keepRows) ShowRows(); if(!CanAct) detail=null; RunsEmptyState=CanAct?DesktopText.Get("ActivityReading"):null;more=HasOlder=false;Publish();
        try {
            foreach(var pair in pairs){
                var definition=facts.FirstOrDefault(p=>p.Definition.Id==pair.PairId)?.Definition;
                async Task Read(string log,bool isCurrent=false){
                    var projection=new ActivityHistory(pair,isCurrent,Choices);long ordinal=0;
                    void Accept(IReadOnlyList<RunLine> items){foreach(var line in items){
                            ordinal=line.Sequence;
                            var local=line.At?.LocalDateTime;
                            if(span==null && local<start) Earlier(local.Value.Date);
                            if(span!=null && (line.At < span.Run!.Start || line.At > SpanEnd(span) || line.Event.Kind == global::SyncShark.Cli.Shared.RunEventKind.Stage))continue;
                            var row=projection.Project(line,span!=null ? "AllActivity" : show,prior=>rows.Remove(prior));
                            if(span==null && !(row?.Run?.InWindow(line.At,start,end,row.Run.Outcome==global::SyncShark.Cli.Shared.RunHistory.Running) ?? !(local<start || local>=end)))continue;
                            if(row==null || cursor!=null && Order(line,cursor)<=0)continue;
                            if(OperationCategory is int category && (line.At == null || global::SyncShark.Cli.Shared.RunHistory.Category(line.Event) != category))continue;
                            if(pathScope?.Matches(line.Event.Path)==false)continue;
                            if(search.Length!=0 && !(row.Run == null ? line.Text : row.Title+" "+row.Subtitle+" "+row.DetailText).Contains(search,StringComparison.CurrentCultureIgnoreCase) && !pair.Name.Contains(search,StringComparison.CurrentCultureIgnoreCase) && !line.Event.Kind.ToString().Contains(search,StringComparison.CurrentCultureIgnoreCase))continue;
                            if(rows.Count==DisplayLimit && Order(line,rows[^1].Line)>0){overflow=true;continue;}
                            line.InsertInto(rows,other=>Order(other.Line,line),()=>{
                                if(row.Run!=null) row.ShowEvents=Command(()=>ShowRunEvents(row));row.OpenPairCommand=Command(()=>OpenPair?.Invoke(row.Line.Pair!),()=>OpenPair!=null);row.WithPathActions(definition,External);return row;
                            });
                            if(rows.Count>DisplayLimit){rows.RemoveAt(DisplayLimit);overflow=true;}
                        }
                        if(rows.Count!=0) ShowRows();
                    }
                    await gate.ReadHistoryAsync(host,generation,new(pair.PairId,log,ShowFiles:span!=null || show!="Runs",Since:span?.Run?.Start ?? start.ToUniversalTime(),Until:span==null?end.ToUniversalTime():SpanEnd(span)?.AddTicks(1),RunWindow:span==null && show!="FileChanges",Scope:pathScope),(result,items)=>{
                        failed|=!result.IsOk();var page=HostOutcomeText.Data<LinePage>(result);Earlier(page?.PreviousUtc?.LocalDateTime.Date);Accept(items);
                        if(log!=current || !result.IsOk() || page is not {Next:null}) return;
                        followingPair=pair.Name;
                        appendHandler=(_,e)=>{if(e.RunId==log)gate.Apply(generation,e,append=>{
                            failed|=append.Error!=null;Accept(append.Lines);more=overflow;Older.RaiseCanExecuteChanged();
                            if(failed || pending==null){RunsEmptyState=failed?DesktopText.Get("ActivityUnreadable"):Runs.Count==0?DesktopText.Get("ActivityNoMatch"):null;OnPropertyChanged(nameof(RunsEmptyState));OnPropertyChanged(nameof(HeaderStatus));OnPropertyChanged(nameof(ReadError));}
                        });};
                        if(host is LiveHost live)live.History.Select(log,page.Position,ordinal);
                        Follow(visible);
                    },scope.Token);
                }
                if(span!=null){await Read(span.Line.Log!);continue;}
                string? after=null;
                do {scope.Token.ThrowIfCancellationRequested();var result=await host.ListLogsAsync(new(pair.PairId,after,start.ToUniversalTime()),scope.Token);
                    if(!result.IsOk() || HostOutcomeText.Data<Page<RunInfo>>(result) is not {} page){failed=true;break;}
                    if(after==null && page.Items.Count==0 && !facts.Any(p=>p.Definition.Id==pair.PairId && p.HistoryReadable))failed=true;
                    foreach(var log in page.Items){scope.Token.ThrowIfCancellationRequested();if(log.PreviousUtc is {} old)Earlier(old.LocalDateTime.Date);else await Read(log.Log,log.Current);}
                    if(page.Next!=null && string.CompareOrdinal(page.Next,after)<=0){failed=true;break;}after=page.Next;
                }while(after!=null);
            }
        }catch(OperationCanceledException) when(scope.IsCancellationRequested){return;}catch(Exception ex){if(gate.IsCurrent(generation))ErrorMessage=ex.Message;failed=true;}
        finally{if(pending==scope)pending=null;}
        await gate.FinishReadAsync(generation,()=>{
            ShowRows(); if(span==null && detail!=null) detail=Runs.FirstOrDefault(r=>Order(r.Line,detail.Line)==0);more=overflow;previousDay=previous;HasOlder=previous.HasValue;RunsEmptyState=failed?DesktopText.Get("ActivityUnreadable"):Runs.Count==0 && CanAct?DesktopText.Get("ActivityNoMatch"):null;Publish();});
    }
    private Task ShowRunEvents(RunLineRowViewModel row) {
        Choices.Clear();pathScope=null;OnPropertyChanged(nameof(ScopeText));marker=row;before=null;search="";show="AllActivity";OperationCategory=null;
        selectedPair=PairOptions.FirstOrDefault(p=>p.PairId==row.Line.Pair);
        OnPropertyChanged(nameof(FilterActive));OnPropertyChanged(nameof(Search));OnPropertyChanged(nameof(Show));OnPropertyChanged(nameof(SelectedPair));SyncNowCommand.RaiseCanExecuteChanged();
        return Load();
    }
    private static DateTimeOffset? SpanEnd(RunLineRowViewModel row) => row.Run!.Outcome is global::SyncShark.Cli.Shared.RunHistory.Running or global::SyncShark.Cli.Shared.RunHistory.Unexpected ? null : row.Line.At;
    private void Publish(){OnPropertyChanged(nameof(Reading));OnPropertyChanged(nameof(Detail));OnPropertyChanged(nameof(PeriodText));OnPropertyChanged(nameof(RunsEmptyState));OnPropertyChanged(nameof(HeaderStatus));OnPropertyChanged(nameof(ReadError));Older.RaiseCanExecuteChanged();}
    public void Dispose(){StopHistory();if(host is LiveHost live)live.FollowChanged-=NotifyFollowing;}
}
