using System.Collections.ObjectModel;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>The full retained log for one run, with ordered live rows and an explicit retry for read failures.</summary>
public sealed class RunDetailViewModel : ViewModelBase, IDisposable
{
    private readonly IHostClient _host;
    private readonly IUiDispatcher _dispatcher;
    private readonly FreshnessGate _freshness;
    private readonly List<RunLine> _history = [], _pending = [];
    private RunRowViewModel _summary;
    private RunLineDetail _detail = RunLineDetail.Simple;
    private bool _isLoading;
    private bool _readFailed;
    private bool following=true;
    private readonly HashSet<RunLineDetail> _loaded = [];
    /// <summary>Only an explicit closed-log answer replaces the table with a centered message.</summary>
    public bool LinesClosed { get; private set; }

    /// <summary>Creates the detail and subscribes to run-marked live lines.</summary>
    public RunDetailViewModel(IHostClient host, IUiDispatcher dispatcher, RunRowViewModel summary)
    {
        _host = host;
        _dispatcher = dispatcher;
        _freshness = new FreshnessGate(dispatcher);
        _summary = summary;
        Lines = [];
        ShowSimpleCommand = Command(() => SetDetailAsync(RunLineDetail.Simple));
        ShowDetailedCommand = Command(() => SetDetailAsync(RunLineDetail.Detailed));
        RetryLogCommand = Command(LoadAsync, () => ReadFailed && !IsLoading);
        host.LiveLinesReceived += OnLiveLinesReceived;
    }

    /// <summary>The run identity.</summary>
    public string RunId => _summary.RunId;

    /// <summary>The run kind and start.</summary>
    public string HeaderText => DesktopText.Format("RunHeaderFormat",
        RunRowViewModel.RunKindText(_summary.Kind),
        _summary.StartText);

    /// <summary>The end and outcome.</summary>
    public string EndText => _summary.EndedAt is { } endedAt
        ? DesktopText.Format("EndedFormat",
            RunRowViewModel.LocalTime(endedAt))
        : DesktopText.Get(IsRunning ? "StillRunning" : "Unavailable");

    /// <summary>How the run ended in words.</summary>
    public string OutcomeText => RunRowViewModel.RunOutcomeText(_summary.Outcome);

    /// <summary>The theme resource key for the outcome colour.</summary>
    public string OutcomeBrushKey => RunRowViewModel.RunOutcomeBrushKey(_summary.Outcome);

    /// <summary>Whether the run is still going.</summary>
    public bool IsRunning => _summary.Outcome == RunOutcome.Running;

    /// <summary>The operation-log rows. A live line inserts only its row; no collection replacement.</summary>
    public ObservableCollection<RunLineRowViewModel> Lines { get; }

    /// <summary>Whether Simple view is selected.</summary>
    public bool IsSimple => _detail == RunLineDetail.Simple;

    /// <summary>Whether Detailed view is selected.</summary>
    public bool IsDetailed => _detail == RunLineDetail.Detailed;

    /// <summary>Whether an unanswered read can be retried.</summary>
    public bool ReadFailed
    {
        get => _readFailed;
        private set { if (SetProperty(ref _readFailed, value)) RetryLogCommand.RaiseCanExecuteChanged(); }
    }

    /// <summary>Whether the current read is pending.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set { if (SetProperty(ref _isLoading, value)) RetryLogCommand.RaiseCanExecuteChanged(); }
    }

    /// <summary>Switches to Simple view.</summary>
    public AsyncRelayCommand ShowSimpleCommand { get; }

    /// <summary>Switches to Detailed view.</summary>
    public AsyncRelayCommand ShowDetailedCommand { get; }

    /// <summary>Retries the failed full read.</summary>
    public AsyncRelayCommand RetryLogCommand { get; }

    /// <summary>Read the selected detail from the beginning; ignore stale replies.</summary>
    public async Task LoadAsync()
    {
        var generation = _freshness.Advance();
        IsLoading = true;
        try
        {
            await _freshness.ReadRunAsync(_host, generation, RunId, _detail, _pending, ApplySnapshot, ex => ShowReadError(ex.Message));
        }
        finally { if (_freshness.IsCurrent(generation)) IsLoading = false; }
    }

    /// <summary>Updates the run's end and outcome when the observation moves forward.</summary>
    public void UpdateSummary(RunRowViewModel summary)
    {
        if (!RunStateRules.IsForward(_summary, summary))
        {
            return;
        }

        var wasRunning = _summary.Outcome == RunOutcome.Running;
        _summary = summary;
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(EndText));
        OnPropertyChanged(nameof(OutcomeText));
        OnPropertyChanged(nameof(OutcomeBrushKey));
        OnPropertyChanged(nameof(IsRunning));
        if (wasRunning && RunStateRules.IsTerminal(summary.Outcome))
        {
            _ = LoadAsync();
        }
    }

    /// <summary>Unsubscribes from run updates and invalidates pending reads.</summary>
    public void Dispose()
    {
        _freshness.Advance();
        SetFollowing(false);
        _host.LiveLinesReceived -= OnLiveLinesReceived;
    }

    internal void SetFollowing(bool enabled) {
        following=enabled;
        if(_host is LiveHost live) live.Follow(live.Detail,enabled && IsRunning && live.Detail.Log==RunId ? e=>{ if(e==null) ShowReadError(DesktopText.Get("RunDetailsUnavailable")); else OnLiveLinesReceived(this,e); } : null);
    }
    private async Task SetDetailAsync(RunLineDetail detail)
    {
        if (_detail == detail) return;

        _detail = detail;
        OnPropertyChanged(nameof(IsSimple));
        OnPropertyChanged(nameof(IsDetailed));
        await LoadAsync();
    }

    private void ShowReadError(string reason) { ErrorMessage = reason; ReadFailed = true; }

    private void ApplySnapshot(ApiResult result, IEnumerable<RunLine> merged)
    {
        LinesClosed = !result.IsOk();
        OnPropertyChanged(nameof(LinesClosed));
        if (LinesClosed)
        {
            _loaded.Clear(); _history.Clear(); Lines.Clear(); ReadFailed = false;
            ErrorMessage = result.Status is ApiResult.Missing or ApiResult.Unreadable ? DesktopText.Get("RunDetailsUnavailable") : result.Reason ?? DesktopText.Get("SyncSharkRefusedRead");
            return;
        }
        if(_host is LiveHost live && HostOutcomeText.Data<LinePage>(result) is {} page) {
            live.Detail.Select(RunId,page.Position,page.Items.Count); SetFollowing(following);
        }
        foreach (var line in merged) Remember(line);
        _loaded.Add(_detail);
        ReadFailed = false;
        ClearError();
        ProjectHistory();
    }

    private void ProjectHistory()
    {
        for (int i = Lines.Count - 1; IsSimple && i >= 0; i--)
            if (Lines[i].IsPerFile) Lines.RemoveAt(i);
        foreach (var line in _history) InsertVisible(line);
    }

    private void OnLiveLinesReceived(object? sender, LiveLinesEventArgs e)
    {
        if (!following || e.RunId != RunId) return;
        _dispatcher.Invoke(() => {
            if (LinesClosed) return;
            if (IsLoading || !_loaded.Contains(_detail)) { _pending.AddRange(e.Lines); if (!IsLoading && _loaded.Count != 0) ProjectHistory(); return; }
            foreach (var line in e.Lines)
                if (Remember(line)) InsertVisible(line);
        });
    }

    private bool Remember(RunLine line) => line.InsertInto(_history, row => row.Sequence.CompareTo(line.Sequence), () => line);

    private void InsertVisible(RunLine line)
    {
        if (!IsSimple || !line.IsPerFile)
            line.InsertInto(Lines, row => row.Sequence.CompareTo(line.Sequence), () => new RunLineRowViewModel(line));
    }
}
