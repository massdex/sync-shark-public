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
    private DateTime readEnd;
    private readonly IStructuredHost commands;
    private ActivityPage? page, working;
    private readonly List<long> displaced=[];
    private CancellationTokenSource? sampling;
    private bool samplingNow;
    internal bool ProgressVisible;
    internal (int First,int Count) Viewport;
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
        SyncNowCommand=Command(async()=>{if(SelectedPair is {} p && p!=PairOption.All){ActionMessage=await SyncAll.SyncAllCoordinator.Repair(commands,p.PairId,p.Name); OnPropertyChanged(nameof(ActionMessage));}},()=>CanAct && SelectedPair!=null && SelectedPair!=PairOption.All);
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
        SampleVisible();
        if (!visible) {
            if (!Reading || page != null) StopHistory();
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
        gate.Advance();
        working=null;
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
    public RunLineRowViewModel? Detail {get=>detail;set { if(value?.Line.IsWorking!=true) SetProperty(ref detail,value); }}
    private void Changed(){OnPropertyChanged(nameof(ScopeText));OperationCategory=null;OnPropertyChanged(nameof(FilterActive));lastDay=null;_=Load();}
    public void SelectPair(string pairId){if(PairOptions.FirstOrDefault(p=>p.PairId==pairId) is {} p)SelectedPair=p;}
    internal Task ApplyPairsAsync(IReadOnlyCollection<PairInfo> pairs,bool usable,bool refresh=false,string? requestedPair=null, (string Path,bool Folder)? scope=null,bool keepRows=false,bool replaced=false)
    {
        if (!usable) OperationCategory=null;
        var options=usable ? pairs.Select(p=>new PairOption(p.Definition.Id,p.Definition.Name,fixture)).Prepend(PairOption.All).ToArray() : [];
        var account = Account();
        var current = page?.Next ?? retryRequest;
        bool changed = replaced || CanAct != usable || usable && readEnd != Bounds.Until ||
            current != null && (current.Account ?? string.Empty) != account ||
            !facts.Select(p => p.Definition.Id).SequenceEqual(pairs.Select(p => p.Definition.Id));
        bool relabel = !PairOptions.SequenceEqual(options);
        bool rotated = !changed && facts.Zip(pairs).Any(x => x.First.CurrentLog != x.Second.CurrentLog);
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
        if (changed || scope != null || refresh && !Reading && marker == null || usable && current!=null && requestedPair!=null && !ActivityReader.SameSelection(current,Selection()))
            return Load(keepRows && !changed);
        if(rotated) { sampling?.Cancel(); working=null; }
        SampleVisible();
        if (page != null && !Reading) {
            if (relabel || rotated) Render(page);
            if (visible && (rotated || relabel)) return Arm();
        }
        return Task.CompletedTask;
    }
    internal static readonly int DisplayLimit = global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize;

    private Task Load(bool keepRows = false)
    {
        StopHistory();
        ClearError();
        if (host is LiveHost live) live.History.Select(null, 0, 0);
        above = []; displaced.Clear();
        page = null;
        retryRequest = null;
        previousDay = null;
        HasOlder = false;
        if (!keepRows) rendered.Clear();
        readEnd = Bounds.Until;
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

    internal void SampleVisible() {
        bool executing=page!=null && facts.Any(p=>(page.Next.Pair==null || p.Definition.Id==page.Next.Pair) && ActivityReader.Executing(p));
        bool active=visible && ProgressVisible && page!=null && above.Count==0 && ActivityReader.Eligible(page.Next.Query) && executing;
        ActivityReader.FollowProgress(ref sampling,active,gate.Token,ct=>Sample(0,ct));
        if(!active && working!=null && page!=null) { working=null; Render(page); }
        if(displaced.Count!=0 && !executing) { displaced.Clear(); if(visible && !Reading) _=Arm(); }
    }
    private async Task<bool> Sample(int move,CancellationToken ct) {
        if(page==null || samplingNow || Reading || above.Count!=0) return false;
        var view=Viewport; var prior=working;
        var request=ActivityReader.ProgressRequest(page.Next,DisplayLimit,view.First,view.Count,prior,displaced,move,page.Rows.Length);
        if(request==null) return false;
        samplingNow=true;
        try {
            var sample=await ActivityReader.Sample(request,()=>commands.Call(HostMethods.For<ActivityRequest>(),request,ct),()=>facts,ct);
            if(ct.IsCancellationRequested || page==null || above.Count!=0 || working!=prior || view!=Viewport) return false;
            if(sample==null) { ErrorMessage=ClientText.Get(ClientKey.ActivityUnreadable); return false; }
            if(ErrorMessage==ClientText.Get(ClientKey.ActivityUnreadable)) ClearError();
            var rows=ActivityReader.AcceptProgress(sample,page.Rows,DisplayLimit,row=>row,displaced,prior);
            working=sample;
            if(move==0 && rows.Length==rendered.Count && rows.Select(r=>r.Line.DisplayKey).SequenceEqual(rendered.Select(vm=>vm.Line.DisplayKey))) {
                for(int i=0;i<sample.Rows.Length;i++) rendered[i].UpdateProgress(sample.Rows[i].Line);
            } else Render(page,rows);
            if(move!=0) await Arm();
            return true;
        } finally { samplingNow=false; }
    }
    internal Task<bool> Scroll(ActivityRead direction, int demand)
    {
        if(visible && !Reading && page!=null && demand>0 && above.Count==0 && (direction==ActivityRead.Older ? working?.Rows.Length>0 : displaced.Count>0))
            return Sample(direction==ActivityRead.Older ? demand : -demand,gate.Token);
        if (!visible || Reading || page == null || demand <= 0 ||
            (direction == ActivityRead.Older ? !page.OlderAvailable || page.Rows.Length == 0 : above.Count == 0))
            return Task.FromResult(false);
        return ReadPage(ActivityReader.ScrollRequest(page.Next, direction, demand, above));
    }

    // Progress, cancellation and acceptance share a generation so an old read cannot update the new selection.
    private async Task<bool> ReadPage(ActivityRequest request, CancellationToken watch = default, bool closed = false)
    {
        if (Reading) return false;
        var generation = gate.Generation;
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(watch, gate.Token);
        pending = scope;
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
        ApiResult? result = null;
        ActivityPage? received = null;
        try {
            result = await commands.StreamAsync(HostMethods.For<ActivityRequest>(), request, Earlier, scope.Token);
            if (result.IsOk() || result.Status == ApiResult.Faults.Partial)
                received = ApiExchange.Optional<ActivityPage>(result);
        } catch (OperationCanceledException) when (scope.IsCancellationRequested) {
            // Cancellation never accepts even a partially received window.
        } catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException or System.Text.Json.JsonException) {
            result = new(ApiResult.Faults.Unavailable, Reason: error.Message);
        }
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

    private bool AcceptPage(ActivityRequest sent, ActivityPage? received, ApiResult? result, bool closed)
    {
        bool listing = retryRequest?.Action == ActivityRead.Open && sent.Action != ActivityRead.Open;
        if (received == null || !ActivityReader.AcceptScroll(sent, received.Next, above)) {
            if (!listing) retryRequest = sent;
            RunsEmptyState = ClientText.Get(ClientKey.ActivityUnreadable);
            Publish();
            return false;
        }
        if (sent.Action == ActivityRead.Open) { above = []; displaced.Clear(); }
        if (!listing) retryRequest = sent.Action == ActivityRead.Open && result?.Reason != null ? sent : null;
        if (closed && sent.Growth is { } growth) {
            var positions = received.Next.Positions!;
            var index = Array.FindIndex(positions, p => p.Pair == growth.Pair && p.Log == growth.Log);
            if (index >= 0 && positions[index].Forward == growth.End && positions[index].Fault == null)
                positions[index] = positions[index] with { Closed = true };
        }
        page = received;
        ClearError();
        Render(received);
        SampleVisible();
        return true;
    }

    // The wake handler must close over the same generation and cursor used to select the log being followed.
    private async Task Arm(CancellationToken watch = default)
    {
        bool delivering = watch.CanBeCanceled;
        var positions = page?.Next.Positions;
        var live = host as LiveHost;
        var generation = gate.Generation;
        if (!visible || positions == null || above.Count != 0 || displaced.Count != 0 || marker != null || lastDay != null ||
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
        async Task Receive(Wake wake, CancellationToken ct) {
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
        appendHandler = (_, e) => {
            if (e.RunId == pos.Log) gate.Apply(generation, e, a => {
                if (!visible || page?.Next.Positions != positions || above.Count != 0 || displaced.Count!=0) return;
                _ = Receive(new(generation, a.Position ?? a.Lines.LastOrDefault()?.RecordEnd, true) { Closed = a.Closed, Fault = a.Error }, default);
            });
        };
        live?.History.Select(pos.Log, pos.Forward, 0);
        Follow(Receive, delivering);
    }

    private void Render(ActivityPage active,HistoryRow[]? rows=null)
    {
        rows ??= ActivityReader.AcceptProgress(working,active.Rows,DisplayLimit,row=>row);
        var prior = Detail;
        DateTime? day = null;
        var pairs = PairOptions.ToDictionary(p => p.PairId);
        var definitions = facts.ToDictionary(p => p.Definition.Id, p => p.Definition);
        var current = rows.ToDictionary(r => r.Line.DisplayKey);
        for (int i = rendered.Count - 1; i >= 0; i--) {
            var old = rendered[i];
            if (!current.TryGetValue(old.Line.DisplayKey, out var row) || old.Run != row.Run || old.PairName != pairs[old.Line.Pair!].Name)
                rendered.RemoveAt(i);
        }
        var kept = rendered.ToDictionary(row => row.Line.DisplayKey);
        for (int i = 0; i < rows.Length; i++) {
            var row = rows[i];
            if (kept.TryGetValue(row.Line.DisplayKey, out var vm)) {
                if(row.Line.IsWorking) vm.UpdateProgress(row.Line);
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
        if (marker != null) Detail = marker;
        else if (prior != null && !rendered.Contains(prior)) Detail = null;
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
        return Load();
    }
    private void Publish(){OnPropertyChanged(nameof(Reading));OnPropertyChanged(nameof(Detail));OnPropertyChanged(nameof(PeriodText));OnPropertyChanged(nameof(RunsEmptyState));OnPropertyChanged(nameof(HeaderStatus));OnPropertyChanged(nameof(ReadError));OnPropertyChanged(nameof(PreviousDay));OnPropertyChanged(nameof(HasOlder));Retry.RaiseCanExecuteChanged();Previous.RaiseCanExecuteChanged();}
    public void Dispose(){StopHistory();if(host is LiveHost live)live.FollowChanged-=NotifyFollowing;}
}
