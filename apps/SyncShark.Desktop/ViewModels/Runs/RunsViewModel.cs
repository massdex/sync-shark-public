using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using EngineText = SyncShark.Core.Contracts.Text;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>The Activity page: its filters, its pair choice and the words around the rows that <see cref="ActivityPages"/> reads.</summary>
public sealed class RunsViewModel : ViewModelBase, IActivityView, IDisposable
{
    private readonly ActivityPages pages;
    private readonly ActivityRows rows;
    private IReadOnlyCollection<PairInfo> facts=[], own=[]; // The shown device's pairs, and this device's.
    private (string,string)? shownDevice;
    private PairOption? selectedPair;
    private string show=ActivityFilter.DefaultShow, period=ActivityFilter.DefaultPeriod, search="";
    private HistoryPath? pathScope;
    private int? operationCategory;
    private RunLineRowViewModel? detail, marker;
    private DateTime? lastDay;
    internal (int First,int Count) Viewport;

    /// <summary>Creates the page.</summary>
    public RunsViewModel(IUiDispatcher dispatcher,IStructuredHost commands,IExternalActions external,EngineSettings? settings=null)
    {
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ErrorMessage)) OnPropertyChanged(nameof(HeaderStatus)); };
        rows=new(Row);
        settings??=SettingsParser.Load();
        RetentionDays=settings.LogRetentionDays;
        Devices=new(dispatcher,commands) {Account=()=>Account(),AccountNames=()=>AccountNames(),Usable=()=>CanAct,
            Picked=()=>ApplyPairsAsync(own,CanAct),Arrived=()=>_ = ApplyPairsAsync(own,CanAct)};
        Host=new(commands,()=>Account(),Devices);
        pages=new(dispatcher,Host,this,settings.StoragePageSize,
            () => (Devices.History, Search.Length == 0 ? null : PairOptions));
        shownDevice=Devices.Selected;
        Devices.PropertyChanged+=(_,e)=>{
            if (e.PropertyName==nameof(Devices.Tip)) { OnPropertyChanged(nameof(FollowText)); if (ReadError==null) OnPropertyChanged(nameof(HeaderStatus)); }
            if (e.PropertyName is not (nameof(Devices.Message) or nameof(Devices.Loading))) return;
            foreach(var name in new[]{nameof(ReadError),nameof(HeaderStatus),nameof(RunsEmptyState),nameof(EmptyText),nameof(RowsExpected)}) OnPropertyChanged(name);
            Retry?.RaiseCanExecuteChanged();
        };
        External=external;
        SyncNowCommand=PairActions.PairAction(Host,target=>target as PairInfo ?? RepairTarget,text=>{if(Devices.Away)return; ActionMessage=text; OnPropertyChanged(nameof(ActionMessage));},
            available:()=>CanAct && !Devices.Away,canStart:()=>!SyncNowCommand!.IsExecuting);
        SyncNowCommand.CanExecuteChanged+=(_,_)=>OnPropertyChanged(nameof(RepairTarget));
        Choices = new(Changed);
        ClearFilters=Command(()=>{ResetFilters(); SelectOption(PairOptions.FirstOrDefault()); Changed();});
        // An accepted page of a run of another device has nothing to repeat, also when it says that a part is missing.
        Retry = Command(() => {
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Retry.ToString());
            if (UnreadableText != null || Devices.Message == null) return pages.Retry();
            Devices.Ask();
            return Task.CompletedTask;
        }, () => CanAct && !Reading && (Devices.Message != null || marker == null || !Devices.Away || UnreadableText != null));
        Previous=Command(()=>{LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(Previous));lastDay=PreviousDay;return Load();},()=>CanAct && marker==null && HasOlder);
        Reset=Command(()=>{LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.ActivityLatest));OperationCategory=null;marker=null;lastDay=null;return Load();},()=>CanAct);
    }

    internal Func<string> Account { get; init; } = () => string.Empty;
    internal Func<IReadOnlyDictionary<string,string>?> AccountNames { get; init; } = () => null;
    internal TimeProvider Clock { get; init; } = TimeProvider.System;
    internal Func<string,Task>? OpenPair { get; set; }
    internal IExternalActions External { get; }
    /// <summary>How many days of logs the host keeps.</summary>
    internal int RetentionDays { get; init; }
    public string RetentionText => ClientText.Format(ClientKey.DayCount,RetentionDays);

    /// <summary>What the pages of the chosen account and device read and act on.</summary>
    internal AccountHost Host { get; }
    /// <summary>The window's choice of device.</summary>
    public DeviceChoice Devices { get; }

    /// <summary>The shown pair's live Repair action; the aggregate and another device's pairs have none.</summary>
    public PairInfo? RepairTarget => Devices.Away ? null : facts.FirstOrDefault(p=>p.Definition.Id==SelectedPair?.PairId);
    public AsyncRelayCommand SyncNowCommand {get;}
    public AsyncRelayCommand ClearFilters {get;}
    public AsyncRelayCommand Retry {get;}
    /// <summary>Steps back to the previous day of activity when older history is available.</summary>
    public AsyncRelayCommand Previous {get;}
    public AsyncRelayCommand Reset {get;}
    /// <summary>The day the reader can step back to before the current view.</summary>
    public DateTime? PreviousDay=>pages.PreviousDay;
    public bool HasOlder=>PreviousDay.HasValue;
    public bool CanAct {get;private set;}
    public bool Reading => pages.Reading;
    /// <summary>Whether rows may still arrive for an empty list.</summary>
    public bool RowsExpected => Reading || Devices.Loading && ReadError==null;
    public string? ActionMessage {get;private set;}

    public ActivityChoices Choices { get; }
    public IReadOnlyList<PairOption> PairOptions {get;private set;}=[];
    public PairOption? SelectedPair {get=>selectedPair;set{if(SetProperty(ref selectedPair,value)){pathScope=null;marker=null;Changed();SyncNowCommand.RaiseCanExecuteChanged();}}}
    public string Show {get=>show;set{if(value!=null && SetProperty(ref show,value)){marker=null;Changed();}}}
    public string Period {get=>period;set{if(value!=null && SetProperty(ref period,value)){marker=null;Changed();}}}
    public string Search {get=>search;set{var scoped=pathScope!=null;pathScope=null;if(SetProperty(ref search,value??"") || scoped)Changed();}}
    internal int? OperationCategory
    {
        get => operationCategory;
        set { if (operationCategory != value) { operationCategory = value; OnPropertyChanged(nameof(FilterActive)); } }
    }
    public bool FilterActive => Choices.Active || pathScope != null || Search.Length != 0 || OperationCategory != null || ActivityFilter.IsActive(Show, Period, SelectedPair?.PairId);
    /// <summary>The current Explorer selection, as shown in the history filter.</summary>
    public string? ScopeText => pathScope is {} s ? ClientText.Format(s.Folder ? ClientKey.ActivityFolderScope : ClientKey.ActivityFileScope,s.Path) : null;

    public IReadOnlyList<RunLineRowViewModel> Runs=>rows.Shown;
    public RunLineRowViewModel? Detail {get=>detail;set=>SetProperty(ref detail,value?.Line.IsWorking==true?null:value);}
    private string? UnreadableText => pages.State==ActivityState.Unreadable ? ClientText.Get(ClientKey.ActivityUnreadable) : null;
    /// <summary>Why the list is empty, or what is wrong with it; null while its rows are complete.</summary>
    public string? RunsEmptyState => pages.State switch {
        ActivityState.Reading => ClientText.Get(ClientKey.ActivityReading), ActivityState.NoMatch => EmptyText, _ => UnreadableText };
    /// <summary>What an empty list says. Another device's list claims no match only once everything it could show was read.</summary>
    public string EmptyText => !Devices.Away ? ClientText.Get(ClientKey.ActivityNoMatch)
        : pages.State==ActivityState.NoMatch && ReadError==null && !Devices.Loading ? ClientText.Get(ClientKey.DeviceNoMatch) : string.Empty;
    public string? ReadError => UnreadableText ?? Devices.Message ?? ErrorMessage;
    public string HeaderStatus => ReadError ?? FollowText;
    public bool Snapshot => !pages.FollowedPairs.Any();
    public string FollowText => Devices.Tip ?? (Snapshot ? ClientText.Get(ClientKey.ActivitySnapshot)
        : ClientText.Format(ClientKey.ActivityFollowing,string.Join(", ",PairOptions.IntersectBy(pages.FollowedPairs,p => p.PairId).Select(p => p.Name))));
    private DateTime Today => Clock.GetLocalNow().Date;
    internal string HistoryPeriod => RetentionDays==ActivityFilter.Days(ActivityFilter.ThirtyDays)?ActivityFilter.ThirtyDays:ActivityFilter.Retention;
    private (DateTime Since, DateTime Until) Bounds => ActivityFilter.Bounds(lastDay??Today, Period == ActivityFilter.Retention ? RetentionDays : ActivityFilter.Days(Period));
    public string PeriodText => marker!=null ? HostOutcomeText.ForPair(marker.PairName,marker.Line.Log!) : ClientText.Format(ClientKey.PeriodFormat,Bounds.Since.ToShortDateString(),(lastDay??Today).ToShortDateString());

    internal void SetVisible(bool value)
    {
        pages.SetVisible(value);
        if (value && CanAct && pages.Opened == null) _ = Load();
    }
    internal Task<bool> Scroll(ActivityRead direction, int demand) => pages.Scroll(direction, demand);
    public void SelectPair(string pairId){if(PairOptions.FirstOrDefault(p=>p.PairId==pairId) is {} p)SelectedPair=p;}

    /// <summary>Takes the filters from Home or Files together, before navigation compares selections.</summary>
    internal void SetHomeFilters(string show, string period, int? category, string search = "") => ResetFilters(show, period, category: category, search: search);

    // Every filter but the pair, together: a filter left out here would survive a change of selection.
    private void ResetFilters(string show=ActivityFilter.DefaultShow,string period=ActivityFilter.DefaultPeriod,HistoryPath? scope=null,int? category=null,string search="")
    {
        Choices.Clear();
        this.show=show;this.period=period;this.search=search;pathScope=scope;operationCategory=category;marker=null;lastDay=null;
        foreach(var name in new[]{nameof(Show),nameof(Period),nameof(Search),nameof(ScopeText),nameof(FilterActive)}) OnPropertyChanged(name);
    }
    private void SelectOption(PairOption? option)
    {
        selectedPair=option;
        OnPropertyChanged(nameof(SelectedPair));OnPropertyChanged(nameof(FilterActive));
        SyncNowCommand.RaiseCanExecuteChanged();
    }
    private void Changed(){OnPropertyChanged(nameof(ScopeText));OperationCategory=null;OnPropertyChanged(nameof(FilterActive));lastDay=null;_=Load();}
    private Task ShowRunEvents(RunLineRowViewModel row) {
        LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.RunEvents));
        ResetFilters(ActivityFilter.AllActivity,period);
        marker=row;
        SelectOption(PairOptions.FirstOrDefault(p=>p.PairId==row.Line.Pair));
        var load = Load();
        if (CanAct) Detail = row;
        return load;
    }

    internal Task ApplyPairsAsync(IReadOnlyCollection<PairInfo> pairs,bool usable,bool refresh=false,string? requestedPair=null, (string Path,bool Folder)? scope=null,bool keepRows=false,bool replace=false)
    {
        if (!usable) OperationCategory=null;
        own=pairs;
        if (Devices.Away) pairs=Devices.Pairs;
        bool wordsChanged = Choices.UseDevice(Devices.Chosen?.Word);
        bool switched=shownDevice!=Devices.Selected;
        if (switched) {
            shownDevice=Devices.Selected;
            pathScope=null;marker=null;lastDay=null;Detail=null;ActionMessage=null;
            OnPropertyChanged(nameof(ScopeText));OnPropertyChanged(nameof(ActionMessage));
        }
        var targetPair=requestedPair??(switched?null:selectedPair?.PairId);
        var options=PairOption.For(PairOptions,usable ? pairs : [],targetPair,includeAll:true);
        IEnumerable<(string,string,string?)> Members(IEnumerable<PairInfo> items,bool logs) => items.Where(p=>string.IsNullOrEmpty(targetPair)||p.Definition.Id==targetPair)
            .Select(p=>(p.Definition.Id,p.Definition.ConnectionId,logs?p.CurrentLog:null));
        bool changed=replace || switched || wordsChanged || CanAct!=usable || !Members(facts,false).ToHashSet().SetEquals(Members(pairs,false));
        bool relabel = !ReferenceEquals(PairOptions,options);
        bool rotated = !changed && !Members(facts,true).ToHashSet().SetEquals(Members(pairs,true));
        facts=pairs;CanAct=usable;OnPropertyChanged(nameof(CanAct));
        if(replace || !usable) Devices.Stop();
        if(relabel){PairOptions=options;OnPropertyChanged(nameof(PairOptions));}
        var pair=options.FirstOrDefault(p=>p.PairId==targetPair)??options.FirstOrDefault();
        if(pair!=selectedPair){
            // Only another pair resets the scope; the same pair under a new name keeps the shown run's events.
            if(pair?.PairId!=selectedPair?.PairId){pathScope=null;marker=null;lastDay=null;changed=true;OnPropertyChanged(nameof(ScopeText));}
            SelectOption(pair);
        }
        if(scope is {} target){
            ResetFilters(period:HistoryPeriod,scope:new(target.Path,target.Folder));
            Detail=null;
        }
        SyncNowCommand.RaiseCanExecuteChanged();Retry.RaiseCanExecuteChanged();Reset.RaiseCanExecuteChanged();
        bool same=usable && ActivityReader.SameSelection(pages.Opened,Selection());
        if(changed || usable && (!same || !pages.Visible && rotated || refresh && marker==null))
            return Load((keepRows || rotated || refresh) && same && !changed);
        if (pages.Behind) return pages.Load(keepRows: true);
        if(relabel) Render();
        return pages.Refresh(rotated || relabel);
    }

    private Task Load(bool keepRows = false)
    {
        ClearError();
        if (!CanAct) Detail = null;
        if (Devices.NewerFormat) Detail = marker = null;
        var read = pages.Load(keepRows);
        if (CanAct) Devices.Follow(DateTime.SpecifyKind(Bounds.Since, DateTimeKind.Local));
        return read;
    }
    private ActivityRequest Selection() {
        var (start,end)=Bounds;
        var query = new ActivityQuery(start, end, show, search, [..Choices.SelectedOperations], [..Choices.SelectedTypes],
            pathScope, OperationCategory, marker?.Run,
            marker?.Run?.Outcome is global::SyncShark.Cli.Shared.RunHistory.Running or global::SyncShark.Cli.Shared.RunHistory.Unexpected
                ? null : marker?.Line.RecordEnd);
        var account = Account();
        return new(ActivityRead.Open, query, account.Length == 0 ? null : account,
            selectedPair == PairOption.All ? null : selectedPair?.PairId, marker?.Line.Log, Device: Devices.Chosen?.Id);
    }

    ActivityRequest? IActivityView.Selection => CanAct && !Devices.NewerFormat ? Selection() : null;
    IReadOnlyCollection<PairInfo> IActivityView.Pairs => facts;
    (int First,int Count) IActivityView.Viewport => Viewport;
    DateTime IActivityView.Today => Today;
    // The follow answers for the period; for a run only its own page says whether its beginning is here.
    void IActivityView.Accepted(TextKey? missing) => ErrorMessage = marker != null && missing is { } key ? EngineText.Get(key) : null;
    void IActivityView.Sampled() => rows.Update(pages.Display, facts);
    void IActivityView.Changed() => Render();

    private void Render()
    {
        rows.Update(pages.Display, facts);
        if (Detail is { } selected && selected != marker && !Reading && !Runs.Contains(selected)) Detail = null;
        foreach (var name in new[]{nameof(Reading),nameof(Detail),nameof(PeriodText),nameof(RunsEmptyState),nameof(EmptyText),nameof(RowsExpected),nameof(Snapshot),nameof(FollowText),nameof(HeaderStatus),
            nameof(ReadError),nameof(PreviousDay),nameof(HasOlder)}) OnPropertyChanged(name);
        Retry.RaiseCanExecuteChanged();
        Previous.RaiseCanExecuteChanged();
    }
    private RunLineRowViewModel Row(HistoryRow row, PairInfo? pair)
    {
        var shown = new RunLineRowViewModel(row.Line, new(row.Line.Pair!, row.PairName), row.Run, Devices.Chosen);
        if (row.Run != null) shown.ShowEvents = Command(() => ShowRunEvents(shown));
        if (!row.Line.IsWorking && !Devices.Away) shown.OpenPairCommand = Command(() => OpenPair!(row.Line.Pair!), () => OpenPair != null);
        return shown.WithPathActions(Devices.Away ? null : pair?.Definition, External);
    }

    /// <summary>Stops the reads and leaves the host.</summary>
    public void Dispose()
    {
        Devices.Dispose();
        pages.Dispose();
    }
}
