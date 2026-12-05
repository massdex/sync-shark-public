using System.Collections.ObjectModel;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>
/// Runs: a pair filter, its recent runs, the selected run's lines and live lines marked by run. Reads are
/// fenced by pair and status generation.
/// </summary>
public sealed class RunsViewModel : ViewModelBase, IDisposable
{
    private readonly IHostClient _host;
    private readonly IUiDispatcher _dispatcher;
    private readonly Dictionary<string, RunRowViewModel> _knownStates = new(StringComparer.Ordinal);
    private readonly FreshnessGate _listFreshness;
    private PairOption? _selectedPair;
    private RunRowViewModel? _selectedRun;
    private RunDetailViewModel? _detail;
    private string? _actionMessage;
    private string? _runsEmptyState;
    private IReadOnlyCollection<PairInfo> pairFacts=[];
    private bool _hostReachable;
    private bool _applyingStatus;
    private bool _disposed;

    /// <summary>Displays the selected pair's fixture history and sends terminal Repair commands.</summary>
    private readonly bool fixture;
    public RunsViewModel(IHostClient host, IUiDispatcher dispatcher, IStructuredHost commands,bool fixture=false)
    {
        this.fixture=fixture;
        _host = host;
        _dispatcher = dispatcher;
        _listFreshness = new FreshnessGate(dispatcher);
        PairOptions = [];
        Runs = [];
        SyncNowCommand = Command(async () => {
            if (SelectedPair is {} pair) ActionMessage = await SyncAll.SyncAllCoordinator.Repair(commands,pair.PairId,pair.Name);
        }, () => CanAct && SelectedPair != null);
    }

    /// <summary>The pairs the filter offers.</summary>
    public ObservableCollection<PairOption> PairOptions { get; }

    /// <summary>The pair whose runs are shown.</summary>
    public PairOption? SelectedPair
    {
        get => _selectedPair;
        set
        {
            if (!SetProperty(ref _selectedPair, value))
            {
                return;
            }

            ClearError();
            SyncNowCommand.RaiseCanExecuteChanged();
            if (_applyingStatus)
            {
                return;
            }

            if (value == null)
            {
                ClearRuns();
            }
            else
            {
                _ = LoadRunsAsync();
            }
        }
    }

    /// <summary>The pair's recent runs.</summary>
    public ObservableCollection<RunRowViewModel> Runs { get; }

    /// <summary>The selected recent run.</summary>
    public RunRowViewModel? SelectedRun
    {
        get => _selectedRun;
        set
        {
            if (!SetProperty(ref _selectedRun, value))
            {
                return;
            }

            _detail?.Dispose();
            _detail = value is null ? null : new RunDetailViewModel(_host, _dispatcher, value);
            OnPropertyChanged(nameof(Detail));
            OnPropertyChanged(nameof(HasDetail));
            if (_detail is not null)
            {
                _ = _detail.LoadAsync();
            }
        }
    }

    /// <summary>The selected run's detail.</summary>
    public RunDetailViewModel? Detail => _detail;

    /// <summary>Whether a run detail is shown.</summary>
    public bool HasDetail => _detail is not null;

    public bool Unavailable => !_hostReachable;
    /// <summary>Whether changing actions are allowed: host usable and not starting.</summary>
    public bool CanAct { get; private set; }

    /// <summary>Why the changing actions are disabled.</summary>
    public string? DisabledReason => CanAct ? null : DesktopText.Get("DisabledReason");

    /// <summary>The last command's progress or terminal result.</summary>
    public string? ActionMessage
    {
        get => _actionMessage;
        private set { if (SetProperty(ref _actionMessage, value)) OnPropertyChanged(nameof(HasActionMessage)); }
    }

    /// <summary>Whether an action message is shown.</summary>
    public bool HasActionMessage => !string.IsNullOrEmpty(ActionMessage);

    /// <summary>The honest empty state for the run list.</summary>
    public string? RunsEmptyState
    {
        get => _runsEmptyState;
        private set
        {
            if (SetProperty(ref _runsEmptyState, value))
            {
                OnPropertyChanged(nameof(HasRunsEmptyState));
            }
        }
    }

    /// <summary>Whether the run list is empty.</summary>
    public bool HasRunsEmptyState => !string.IsNullOrEmpty(_runsEmptyState);

    /// <summary>Request a terminal Repair result for the selected pair.</summary>
    public AsyncRelayCommand SyncNowCommand { get; }

    internal async Task ApplyPairsAsync(IReadOnlyCollection<PairInfo> pairs, bool usable, bool refresh=false, string? requestedPair=null)
    {
        var previousId=SelectedPair?.PairId;
        var before=pairFacts.FirstOrDefault(p=>p.Definition.Id==previousId);
        pairFacts=pairs;
        _hostReachable=usable;
        OnPropertyChanged(nameof(Unavailable));
        CanAct = usable;
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(DisabledReason));
        if (!_hostReachable)
        {
            _applyingStatus = true;
            ActionMessage = null;
            SelectedPair = null;
            PairOptions.Clear();
            _applyingStatus = false;
            ClearRuns();
            RunsEmptyState = null;
            SyncNowCommand.RaiseCanExecuteChanged();
            return;
        }

        _applyingStatus = true;
        var options=pairs.Select(p=>new PairOption(p.Definition.Id,p.Definition.Name,fixture));
        if(!PairOptions.SequenceEqual(options)) { PairOptions.Clear(); foreach(var option in options) PairOptions.Add(option); }
        var target=PairOptions.FirstOrDefault(p=>p.PairId==(requestedPair??previousId))??PairOptions.FirstOrDefault();
        SelectedPair=target;
        _applyingStatus=false;
        var after=pairFacts.FirstOrDefault(p=>p.Definition.Id==target?.PairId);
        if(target==null) { ClearRuns(); RunsEmptyState=DesktopText.Get("NoPairsRuns"); }
        else if(refresh || previousId!=target.PairId || before?.Running!=after?.Running || before?.CurrentLog!=after?.CurrentLog || (after?.RunningFull?.Log ?? after?.LastEndedFull?.Log) is {} log && log!=(before?.RunningFull?.Log ?? before?.LastEndedFull?.Log) && !Runs.Any(row=>row.RunId==log))
            await LoadRunsAsync();
        else if(before?.RunningFull!=after?.RunningFull || before?.LastEndedFull!=after?.LastEndedFull || before?.HistoryReadable!=after?.HistoryReadable)
            BindRows(target.PairId,Runs.Where(row=>row.Kind==RunKind.AutoSync).Concat(RunRowViewModel.Recent([],after)).ToArray());

        SyncNowCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Selects one pair by identity, for the tray's activity link.</summary>
    public void SelectPair(string pairId)
    {
        var option = PairOptions.FirstOrDefault(item => item.PairId == pairId);
        if (option is not null)
        {
            SelectedPair = option;
        }
    }

    /// <summary>Disposes the open run detail's live subscription.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _detail?.Dispose();
    }

    private async Task LoadRunsAsync()
    {
        var pair = SelectedPair;
        if (pair is null)
        {
            ClearRuns();
            RunsEmptyState = DesktopText.Get("NoPairsRuns");
            return;
        }

        var generation = _listFreshness.Advance();
        await _listFreshness.ApplyAsync(generation,
            cancellationToken => _host.GetRecentRunsAsync(pair.PairId, cancellationToken),
            result => ApplyRecentRuns(pair.PairId, result),
            apply => SelectedPair?.PairId == pair.PairId && _hostReachable,
            CancellationToken.None,
            onError: exception =>
            {
                ClearRuns();
                ErrorMessage = exception.Message;
            });
    }

    private void ApplyRecentRuns(string pairId, ApiResult result)
    {
        if (!result.IsOk() || HostOutcomeText.Data<Page<RunInfo>>(result) is not {} page)
        {
            ClearRuns();
            ErrorMessage = result.Reason ?? DesktopText.Get("SyncSharkCouldNotRead");
            return;
        }

        ClearError();

        BindRows(pairId,RunRowViewModel.Recent(page.Items,pairFacts.FirstOrDefault(p=>p.Definition.Id==pairId)));
    }

    private void BindRows(string pairId,IEnumerable<RunRowViewModel> rows) {
        var selectedRunId=SelectedRun?.RunId;
        var facts=pairFacts.FirstOrDefault(p=>p.Definition.Id==pairId);
        Runs.Clear();
        foreach (var run in rows)
        {
            var effective = EffectiveSummary(run);
            Runs.Add(effective);
        }

        RunsEmptyState = Runs.Count == 0 ? DesktopText.Get(facts?.HistoryReadable == true ? "NoRecentRuns" : "Unavailable") : null;
        var target = selectedRunId is null
            ? Runs.FirstOrDefault(run => run.IsRunning) ?? Runs.FirstOrDefault()
            : Runs.FirstOrDefault(run => run.RunId == selectedRunId) ?? Runs.FirstOrDefault();
        if (target is null)
        {
            SelectedRun = null;
        }
        else if (SelectedRun?.RunId == target.RunId && _detail is not null)
        {
            _detail.UpdateSummary(target);
        }
        else
        {
            SelectedRun = target;
        }
    }

    private RunRowViewModel EffectiveSummary(RunRowViewModel summary)
    {
        if (_knownStates.TryGetValue(summary.RunId, out var current) &&
            !RunStateRules.IsForward(current, summary))
        {
            return current;
        }

        _knownStates[summary.RunId] = summary;

        return summary;
    }

    private void ClearRuns()
    {
        _listFreshness.Advance();
        SelectedRun = null;
        Runs.Clear();
        RunsEmptyState = null;
    }

}
