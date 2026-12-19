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
    /// <summary>Takes Home's filters together; navigation compares them with the current selection.</summary>
    internal void SetHomeFilters(string show, string period, int? category)
    {
        Choices.Clear();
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
    private CancellationTokenSource? sampling;
    internal (int First,int Count) Viewport;
    private HistoryRow[] display=[];
    private long? before;
    private bool moreWork;
    private readonly IStructuredHost commands;
    private ActivityPage? page;
    private List<HistoryKey> above = [];
    private ActivityRequest? retryRequest;
    internal Func<string> Account { get; init; } = () => string.Empty;
    private DateTime? previousDay;
    private CancellationTokenSource? pending;
    public bool Reading => pending != null;
    private IReadOnlyCollection<PairInfo> facts=[];
    internal Func<string,Task>? OpenPair { get; set; }
    internal IExternalActions External { get; set; } = new WpfExternalActions();
    public RunsViewModel(IHostClient host,IUiDispatcher dispatcher,IStructuredHost commands,bool fixture=false)
    {
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ErrorMessage)) OnPropertyChanged(nameof(HeaderStatus)); };
        this.host=host; gate=new(dispatcher); this.fixture=fixture; this.commands=commands;
        if(host is LiveHost live) live.FollowChanged+=NotifyFollowing;
        SyncNowCommand=SyncAll.SyncAllCoordinator.PairAction(commands,target=>target as PairInfo ?? RepairTarget,text=>{ActionMessage=text; OnPropertyChanged(nameof(ActionMessage));},
            available:()=>CanAct,canStart:()=>!SyncNowCommand!.IsExecuting);
        SyncNowCommand.CanExecuteChanged+=(_,_)=>OnPropertyChanged(nameof(RepairTarget));
        Choices = new(Changed);
        ClearFilters=Command(()=>{Choices.Clear(); search=""; show=ActivityFilter.DefaultShow; period=ActivityFilter.DefaultPeriod; selectedPair=PairOptions.FirstOrDefault(); pathScope=null;marker=null;
            foreach(var name in new[]{nameof(Search),nameof(Show),nameof(Period),nameof(SelectedPair)}) OnPropertyChanged(name);
            SyncNowCommand.RaiseCanExecuteChanged(); Changed();});
        Retry = Command(() => retryRequest is { } request ? ReadPage(request) :
            page?.Next.Positions!.Any(p => p.Fault != null) == true ? ReadPage(page.Next with { Action = ActivityRead.Retry }) : Load(),
            () => CanAct && !Reading);
        Previous=Command(()=>{lastDay=previousDay;return Load();},()=>CanAct && marker==null && HasOlder);
        Reset=Command(()=>{OperationCategory=null;marker=null;lastDay=null;return Load();},()=>CanAct);
    }
    /// <summary>The shown pair's live Repair action; the aggregate has none.</summary>
    public PairInfo? RepairTarget => facts.FirstOrDefault(p=>p.Definition.Id==SelectedPair?.PairId);
    public AsyncRelayCommand SyncNowCommand {get;}
    public AsyncRelayCommand ClearFilters {get;}
    public AsyncRelayCommand Retry {get;}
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
    internal void SetVisible(bool value)
    {
        if (visible == value) return;
        visible = value;
        if (!visible) {
            sampling?.Cancel();
            if (page!=null && Reading) StopHistory();
            else Follow();
        }
        else if (page == null && CanAct && !Reading && retryRequest == null) _ = Load();
        else if (!Reading) _ = Arm();
    }

    private void Follow(Func<Wake,CancellationToken,Task>? wake = null, bool delivering = false)
    {
        if (host is LiveHost live) {
            // An awaited delivery still owns this watch; let its loop publish the new cursor.
            if (delivering) live.History.Wake = wake;
            else live.Follow(live.History, null, wake);
        } else if (wake != null) host.LiveLinesReceived += appendHandler;
        else host.LiveLinesReceived -= appendHandler;
        if (wake == null) appendHandler = null;
        NotifyFollowing();
    }

    private void StopHistory()
    {
        sampling?.Cancel();
        gate.Advance();
        pending = null;
        Follow();
    }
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
    public RunLineRowViewModel? Detail {get=>detail;set=>SetProperty(ref detail,value?.Line.IsWorking==true?null:value);}
    private void Changed(){OnPropertyChanged(nameof(ScopeText));OperationCategory=null;OnPropertyChanged(nameof(FilterActive));lastDay=null;_=Load();}
    public void SelectPair(string pairId){if(PairOptions.FirstOrDefault(p=>p.PairId==pairId) is {} p)SelectedPair=p;}
    internal Task ApplyPairsAsync(IReadOnlyCollection<PairInfo> pairs,bool usable,bool refresh=false,string? requestedPair=null, (string Path,bool Folder)? scope=null,bool keepRows=false,bool replace=false)
    {
        if (!usable) OperationCategory=null;
        var options=usable ? pairs.Select(p=>new PairOption(p.Definition.Id,p.Definition.Name,fixture)).Prepend(PairOption.All).ToArray() : [];
        var current = retryRequest?.Action==ActivityRead.Open ? retryRequest : page?.Next;
        var targetPair=requestedPair??selectedPair?.PairId;
        IEnumerable<(string,string,string?)> Members(IEnumerable<PairInfo> items,bool logs) => items.Where(p=>string.IsNullOrEmpty(targetPair)||p.Definition.Id==targetPair)
            .Select(p=>(p.Definition.Id,p.Definition.ConnectionId,logs?p.CurrentLog:null));
        bool changed=replace || CanAct!=usable || !Members(facts,false).ToHashSet().SetEquals(Members(pairs,false));
        bool relabel = !PairOptions.SequenceEqual(options);
        bool rotated = !changed && !Members(facts,true).ToHashSet().SetEquals(Members(pairs,true));
        facts=pairs;CanAct=usable;OnPropertyChanged(nameof(CanAct));OnPropertyChanged(nameof(Unavailable));
        if(relabel){PairOptions=options;OnPropertyChanged(nameof(PairOptions));}
        var pair=options.FirstOrDefault(p=>p.PairId==(requestedPair??selectedPair?.PairId))??options.FirstOrDefault();
        if(pair!=selectedPair){
            // Only another pair resets the scope; the same pair under a new name keeps the shown run's events.
            if(pair?.PairId!=selectedPair?.PairId){pathScope=null;marker=null;lastDay=null;}
            changed |= pair?.PairId != selectedPair?.PairId;
            selectedPair=pair;
            foreach(var name in new[]{nameof(ScopeText),nameof(SelectedPair),nameof(FilterActive)}) OnPropertyChanged(name);
        }
        if(scope is {} target)SetPathScope(target.Path,target.Folder);
        SyncNowCommand.RaiseCanExecuteChanged();Retry.RaiseCanExecuteChanged();Reset.RaiseCanExecuteChanged();
        bool same=usable && ActivityReader.SameSelection(current,Selection());
        if(changed || usable && (!same || !visible && rotated || refresh && marker==null))
            return Load((keepRows || rotated || refresh) && same && !changed);
        if (page != null && !Reading) {
            if (relabel) Render(page);
            if (visible && (rotated || relabel)) return Arm();
            if(visible && above.Count==0) _=Progress();
        }
        return Task.CompletedTask;
    }
    internal static readonly int DisplayLimit = global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize;

    private Task Load(bool keepRows = false)
    {
        StopHistory();
        ClearError();
        if (host is LiveHost live) live.History.Select(null, 0, 0);
        above = [];
        page = null;
        retryRequest = null;
        previousDay = null;
        HasOlder = false;
        if (!keepRows) rendered.Clear();
        display=[];
        before=null;
        moreWork=false;
        if (!CanAct) {
            Detail = null;
            RunsEmptyState = null;
            Publish();
            return Task.CompletedTask;
        }
        return ReadPage(Selection());
    }
    private ActivityRequest Selection() {
        var (start,end)=Bounds;
        var query = new ActivityQuery(start, end, show, search, [..Choices.SelectedOperations], [..Choices.SelectedTypes],
            pathScope, OperationCategory, marker?.Run,
            marker?.Run?.Outcome is global::SyncShark.Cli.Shared.RunHistory.Running or global::SyncShark.Cli.Shared.RunHistory.Unexpected
                ? null : marker?.Line.RecordEnd);
        var account = Account();
        return new(ActivityRead.Open, query, account.Length == 0 ? null : account,
            selectedPair == PairOption.All ? null : selectedPair?.PairId, marker?.Line.Log);
    }

    internal Task<bool> Scroll(ActivityRead direction, int demand)
    {
        if (!visible || Reading || page == null || demand <= 0 ||
            !ActivityReader.CanScroll(page,display,moreWork,before,above.Count,direction==ActivityRead.Older))
            return Task.FromResult(false);
        var request=ActivityReader.ScrollRequest(page.Next,direction,demand,above,display,before);
        return request.Action==ActivityRead.Progress ? Progress(request) : ReadPage(request);
    }
    private Task<bool> Progress(ActivityRequest? move=null) => ActivityReader.FollowProgress(ref sampling,gate.Token,
        ()=> (visible && above.Count==0 ? page?.Next:null,facts,DisplayLimit,Viewport.First,Viewport.Count,display,before,moreWork),commands.Call,
        (work,boundary,more)=> {
            bool moved=before!=boundary, same=more==moreWork && display.TakeWhile(r=>r.Line.IsWorking).Select(r=>r.Line.DisplayKey).SequenceEqual(work.Select(r=>r.Line.DisplayKey));
            before=boundary;
            moreWork=more;
            if(same && RunsEmptyState!=ClientText.Get(ClientKey.ActivityUnreadable)) {
                for(int i=0;i<work.Length;i++) {
                    display[i]=work[i];
                    rendered[i].UpdateProgress(work[i].Line);
                }
            } else if(page!=null) Render(page,work);
            if(moved && !Reading) _=Arm();
        },()=>{
            RunsEmptyState=ClientText.Get(ClientKey.ActivityUnreadable);
            Publish();
        },move);

    // Progress, cancellation and acceptance share a generation so an old read cannot update the new selection.
    private async Task<bool> ReadPage(ActivityRequest request, CancellationToken watch = default, bool closed = false)
    {
        if (Reading) return false;
        var generation = gate.Generation;
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(watch, gate.Token);
        pending = scope;
        if(request.Prefix!=null) sampling?.Cancel();
        if (!watch.CanBeCanceled) Follow();
        if (request.Action == ActivityRead.Open) {
            retryRequest = request;
            RunsEmptyState = ClientText.Get(ClientKey.ActivityReading);
        }
        Publish();
        Task Earlier(System.Text.Json.JsonElement day) => gate.FinishReadAsync(generation, () => {
            if (scope.IsCancellationRequested || pending != scope) return;
            previousDay = day.GetDateTime();
            HasOlder = true;
            Publish();
        });
        var (result, received) = await Fetch(request, Earlier, scope.Token);
        bool accepted = false;
        Task follow = Task.CompletedTask;
        await gate.FinishReadAsync(generation, () => {
            if (pending != scope) return;
            pending = null;
            if (scope.IsCancellationRequested) { Publish(); return; }
            if (result?.Status == ApiResult.Faults.Missing && request.Action != ActivityRead.Open) {
                above = [];
                page = null;
                rendered.Clear();
                follow = ReadPage(new(ActivityRead.Open, request.Query, request.Account, request.Pair, request.DetailLog), watch);
                return;
            }
            accepted = AcceptPage(request, received, result, closed);
            follow = Arm(watch);
        });
        await follow;
        return accepted && gate.IsCurrent(generation);
    }

    private async Task<(ApiResult? Result, ActivityPage? Page)> Fetch(ActivityRequest request, Func<System.Text.Json.JsonElement,Task> earlier, CancellationToken token)
    {
        ApiResult? result = null;
        ActivityPage? received = null;
        try {
            result = await commands.StreamAsync(HostMethods.For<ActivityRequest>(), request, earlier, token);
            if (result.IsOk() || result.Status == ApiResult.Faults.Partial)
                received = ApiExchange.Optional<ActivityPage>(result);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            // Cancellation never accepts even a partially received window.
        } catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException or System.Text.Json.JsonException) {
            result = new(ApiResult.Faults.Unavailable, Reason: error.Message);
        }
        return (result, received);
    }

    private bool AcceptPage(ActivityRequest sent, ActivityPage? received, ApiResult? result, bool closed)
    {
        bool listing = retryRequest?.Action == ActivityRead.Open && sent.Action != ActivityRead.Open;
        if (received == null || !ActivityReader.AcceptScroll(sent, received.Next, above)) {
            if (!listing) retryRequest = sent;
            RunsEmptyState = ClientText.Get(ClientKey.ActivityUnreadable);
            Publish();
            return false;
        }
        if (sent.Action == ActivityRead.Open) {
            above = [];
            before=null;
        }
        if (!listing) retryRequest = sent.Action == ActivityRead.Open && result?.Reason != null ? sent : null;
        if (closed && sent.Growth is { } growth) {
            var positions = received.Next.Positions!;
            var index = Array.FindIndex(positions, p => p.Pair == growth.Pair && p.Log == growth.Log);
            if (index >= 0 && positions[index].Forward == growth.End && positions[index].Fault == null)
                positions[index] = positions[index] with { Closed = true };
        }
        if(above.Count!=0 || sent.Action==ActivityRead.Open) {
            display=[];
            moreWork=false;
        }
        page = received;
        ClearError();
        Render(received);
        return true;
    }

    // The wake handler must close over the same generation and cursor used to select the log being followed.
    private async Task Arm(CancellationToken watch = default)
    {
        bool delivering = watch.CanBeCanceled;
        var positions = page?.Next.Positions;
        var live = host as LiveHost;
        var generation = gate.Generation;
        if(visible && positions!=null && above.Count==0) _=Progress();
        if (!visible || positions == null || before!=null || above.Count != 0 || marker != null || lastDay != null ||
            retryRequest is { Growth: not null } or { Action: ActivityRead.Retry } or { Action: ActivityRead.Newer, Prefix: null }) {
            Follow(delivering: delivering);
            return;
        }
        var current = facts.Where(f => f.CurrentLog != null && (selectedPair == PairOption.All || selectedPair?.PairId == f.Definition.Id));
        var pos = positions.FirstOrDefault(p => !p.Closed && p.Log == live?.History.Log) ??
            positions.Join(current, p => (p.Pair, p.Log), f => (f.Definition.Id, f.CurrentLog!), (p, _) => p).FirstOrDefault(p => !p.Closed);
        // Finish a retired designated log before switching that pair to the new writer.
        var added = current.ExceptBy(positions.Select(p => (p.Pair, p.Log)), f => (f.Definition.Id, f.CurrentLog!))
            .FirstOrDefault(f => f.Definition.Id != pos?.Pair);
        if (added != null && retryRequest == null) {
            await ReadPage(page!.Next with { Action = ActivityRead.Newer, Growth = new(added.Definition.Id, added.CurrentLog!, null) }, watch);
            return;
        }
        if (pos == null || pos.Fault != null) {
            live?.History.Select(null, 0, 0);
            Follow(delivering: delivering);
            return;
        }
        if (!delivering && appendHandler != null) Follow();
        followingPair = PairOptions.First(p => p.PairId == pos.Pair).Name;
        appendHandler = (_, e) => {
            if (e.RunId == pos.Log) gate.Apply(generation, e, a => {
                if (!visible || page?.Next.Positions != positions || above.Count != 0) return;
                _ = Receive(new(generation, a.Position ?? a.Lines.LastOrDefault()?.RecordEnd, true) { Closed = a.Closed, Fault = a.Error }, default, generation, positions, pos);
            });
        };
        live?.History.Select(pos.Log, pos.Forward, 0);
        Follow((wake, ct) => Receive(wake, ct, generation, positions, pos), delivering);
    }

    private async Task Receive(Wake wake, CancellationToken ct, long generation, HistoryPosition[] positions, HistoryPosition pos) {
        if (ct.IsCancellationRequested || !gate.IsCurrent(generation) || Reading || page == null) return;
        if (wake.Fault != null || wake.Position is not { } end || end < pos.Forward) {
            retryRequest = page.Next with { Action = ActivityRead.Newer };
            RunsEmptyState = ClientText.Get(ClientKey.ActivityUnreadable);
            Publish();
            await Arm(ct);
        } else if (end > pos.Forward) {
            await ReadPage(page.Next with { Action = ActivityRead.Newer, Growth = new(pos.Pair, pos.Log, end) }, ct, wake.Closed);
        } else if (wake.Closed) {
            positions[Array.IndexOf(positions, pos)] = pos with { Closed = true };
            await Arm(ct);
        }
    }

    private void Render(ActivityPage active,HistoryRow[]? work=null)
    {
        DateTime? day = null;
        var pairs = PairOptions.ToDictionary(p => p.PairId);
        var definitions = facts.ToDictionary(p => p.Definition.Id, p => p.Definition);
        display=ActivityReader.Display(work??display,active.Rows,DisplayLimit,moreWork);
        var current = display.ToDictionary(r => r.Line.DisplayKey);
        for (int i = rendered.Count - 1; i >= 0; i--) {
            var old = rendered[i];
            if (!current.TryGetValue(old.Line.DisplayKey, out var row) || old.Run != row.Run || old.PairName != pairs[old.Line.Pair!].Name)
                rendered.RemoveAt(i);
        }
        var kept = rendered.ToDictionary(row => row.Line.DisplayKey);
        for (int i = 0; i < display.Length; i++) {
            var row = display[i];
            if (kept.TryGetValue(row.Line.DisplayKey, out var vm)) {
                vm.UpdateProgress(row.Line);
                if (rendered[i] != vm) rendered.Move(rendered.IndexOf(vm), i);
            } else {
                var pair = pairs[row.Line.Pair!];
                vm = new(row.Line, pair, row.Run);
                if (row.Run != null) vm.ShowEvents = Command(() => ShowRunEvents(vm));
                if(!row.Line.IsWorking) vm.OpenPairCommand = Command(() => OpenPair!(pair.PairId), () => OpenPair != null);
                vm.WithPathActions(definitions.GetValueOrDefault(pair.PairId), External);
                rendered.Insert(i, vm);
            }
            vm.Heading = day != vm.Day ? vm.Day : null;
            day = vm.Day;
        }
        if (Detail is { } selected && selected != marker && !rendered.Contains(selected)) Detail = null;
        previousDay = active.Next.PreviousDay;
        HasOlder = previousDay.HasValue;
        RunsEmptyState = retryRequest != null || active.Next.Positions!.Any(p => p.Fault != null)
            ? ClientText.Get(ClientKey.ActivityUnreadable) : Runs.Count == 0 ? ClientText.Get(ClientKey.ActivityNoMatch) : null;
        Publish();
    }
    private Task ShowRunEvents(RunLineRowViewModel row) {
        Choices.Clear();pathScope=null;OnPropertyChanged(nameof(ScopeText));marker=row;search="";show=ActivityFilter.AllActivity;OperationCategory=null;
        selectedPair=PairOptions.FirstOrDefault(p=>p.PairId==row.Line.Pair);
        OnPropertyChanged(nameof(FilterActive));OnPropertyChanged(nameof(Search));OnPropertyChanged(nameof(Show));OnPropertyChanged(nameof(SelectedPair));SyncNowCommand.RaiseCanExecuteChanged();
        var load = Load();
        Detail = row;
        return load;
    }
    private void Publish(){OnPropertyChanged(nameof(Reading));OnPropertyChanged(nameof(Detail));OnPropertyChanged(nameof(PeriodText));OnPropertyChanged(nameof(RunsEmptyState));OnPropertyChanged(nameof(HeaderStatus));OnPropertyChanged(nameof(ReadError));OnPropertyChanged(nameof(PreviousDay));OnPropertyChanged(nameof(HasOlder));Retry.RaiseCanExecuteChanged();Previous.RaiseCanExecuteChanged();}
    public void Dispose(){StopHistory();if(host is LiveHost live)live.FollowChanged-=NotifyFollowing;}
}
