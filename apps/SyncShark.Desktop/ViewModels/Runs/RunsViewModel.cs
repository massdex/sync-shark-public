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
    private readonly Dictionary<string, RunSummary> _knownStates = new(StringComparer.Ordinal);
    private readonly FreshnessGate _listFreshness;
    private PairOption? _selectedPair;
    private RunRowViewModel? _selectedRun;
    private RunDetailViewModel? _detail;
    private string? _actionMessage;
    private readonly Dictionary<string, string> _readErrors = new();
    private string? _runsEmptyState;
    private bool _hostReachable;
    private bool _applyingStatus;
    private bool _disposed;

    /// <summary>Displays the selected pair's fixture history and sends terminal Repair commands.</summary>
    public RunsViewModel(IHostClient host, IUiDispatcher dispatcher, IStructuredHost commands)
    {
        _host = host;
        _dispatcher = dispatcher;
        _listFreshness = new FreshnessGate(dispatcher);
        PairOptions = [];
        Runs = [];
        SyncNowCommand = Command(() => {
            ClearError();
            if (SelectedPair is {} pair) ActionMessage = HostOutcomeText.Display(commands.ForPair("repair", pair.PairId));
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
            if (!_applyingStatus && _selectedPair?.PairId != value?.PairId) _actionMessage = null;
            if (!SetProperty(ref _selectedPair, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ActionMessage));
            OnPropertyChanged(nameof(HasActionMessage));
            SyncNowCommand.RaiseCanExecuteChanged();
            _listFreshness.Advance();
            if (_applyingStatus)
            {
                return;
            }

            if (value?.HasFixtureData != true)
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
            _detail = value is null ? null : new RunDetailViewModel(_host, _dispatcher, value.Summary);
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

    /// <summary>The current pair's read error or last command output.</summary>
    public string? ActionMessage
    {
        get => SelectedPair is {} pair && _readErrors.TryGetValue(pair.PairId, out var error) ? error : _actionMessage;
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

    /// <summary>Applies one status read; never keeps stale run data when the host is unreachable.</summary>
    public void ApplyStatus(HostStatusResult status, bool isStarting, bool hostUsable)
    {
        _ = ApplyStatusAsync(status, isStarting, hostUsable);
    }

    /// <summary>Applies one status read and completes after its run load; tests use this to fence a read.</summary>
    public async Task ApplyStatusAsync(HostStatusResult status, bool isStarting, bool hostUsable)
    {
        _hostReachable = status.Reachability == HostReachability.Ok;
        OnPropertyChanged(nameof(Unavailable));
        CanAct = _hostReachable && hostUsable && !isStarting;
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(DisabledReason));
        _listFreshness.Advance();
        if (!_hostReachable)
        {
            _applyingStatus = true;
            _actionMessage = null;
            SelectedPair = null;
            PairOptions.Clear();
            _applyingStatus = false;
            ClearRuns();
            RunsEmptyState = null;
            SyncNowCommand.RaiseCanExecuteChanged();
            return;
        }

        var previousId = SelectedPair?.PairId;
        _applyingStatus = true;
        PairOptions.Clear();
        foreach (var pair in status.Pairs)
        {
            PairOptions.Add(new PairOption(pair.PairId, pair.Name, pair.ChangesWaitingToThisPc.HasValue));
        }

        var target = previousId is null
            ? PairOptions.FirstOrDefault()
            : PairOptions.FirstOrDefault(option => option.PairId == previousId) ?? PairOptions.FirstOrDefault();
        if (previousId != target?.PairId) _actionMessage = null;
        SelectedPair = target;
        _applyingStatus = false;
        if (target?.HasFixtureData != true)
        {
            ClearRuns();
            RunsEmptyState = target == null ? DesktopText.Get("NoPairsRuns") : null;
        }
        else
        {
            await LoadRunsAsync();
        }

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
                ApplyReadOutcome(pair.PairId, exception.Message);
            });
    }

    private void ApplyRecentRuns(string pairId, RecentRunsResult result)
    {
        if (result.Outcome != ChangeOutcome.Done)
        {
            ClearRuns();
            ApplyReadOutcome(pairId,
                HostOutcomeText.Message(result.Outcome, result.RefusalText) ?? DesktopText.Get("SyncSharkCouldNotRead"));
            return;
        }

        ApplyReadOutcome(pairId, null);

        var selectedRunId = SelectedRun?.RunId;
        Runs.Clear();
        foreach (var run in result.Runs)
        {
            var effective = EffectiveSummary(run);
            Runs.Add(new RunRowViewModel(effective));
        }

        RunsEmptyState = Runs.Count == 0 ? DesktopText.Get("NoRecentRuns") : null;
        var target = selectedRunId is null
            ? Runs.FirstOrDefault(run => run.IsRunning) ?? Runs.FirstOrDefault()
            : Runs.FirstOrDefault(run => run.RunId == selectedRunId) ?? Runs.FirstOrDefault();
        if (target is null)
        {
            SelectedRun = null;
        }
        else if (SelectedRun?.RunId == target.RunId && _detail is not null)
        {
            _detail.UpdateSummary(target.Summary);
        }
        else
        {
            SelectedRun = target;
        }
    }

    private RunSummary EffectiveSummary(RunSummary summary)
    {
        if (_knownStates.TryGetValue(summary.RunId, out var current) &&
            !RunStateRules.IsForward(current, summary))
        {
            return current;
        }

        _knownStates[summary.RunId] = summary;

        return summary;
    }

    private void ApplyReadOutcome(string pairId, string? message)
    {
        if (message == null) _readErrors.Remove(pairId);
        else _readErrors[pairId] = message;
        OnPropertyChanged(nameof(ActionMessage));
        OnPropertyChanged(nameof(HasActionMessage));
    }

    private void ClearRuns()
    {
        _listFreshness.Advance();
        SelectedRun = null;
        Runs.Clear();
        RunsEmptyState = null;
    }

}
