using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>Presents the selected pair's status and links Home actions to their target pages.</summary>
public sealed class HomeViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private ReleasedPair? selected;
    private string output = string.Empty;
    /// <summary>Binds Home actions and navigation to the supplied host and page callbacks.</summary>
    public HomeViewModel(IStructuredHost host, Action<string?> openPairs, Action<string?> openRuns, Action<string?> openNotices)
    {
        this.host = host; selected = host.Pairs.FirstOrDefault();
        Sync = Command(() => Run("repair")); Pause = Command(() => Run("pause")); Resume = Command(() => Run("resume"));
        SyncAll = Command(() => Output = Massdex.SyncShark.Desktop.ViewModels.SyncAll.SyncAllCoordinator.RepairEnabledPairs(host));
        PairsPage = Command(() => openPairs(Selected?.Id)); RunsPage = Command(() => openRuns(Selected?.Id)); NoticesPage = Command(() => openNotices(Selected?.Id));
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IReadOnlyCollection<ReleasedPair> Pairs => host.Pairs;
    /// <summary>The currently selected target for the page's commands.</summary>
    public ReleasedPair? Selected { get => selected; set { if (SetProperty(ref selected, value)) NotifySelectedFacts(); } }
    /// <summary>The number of non-ignored notices for the selected pair.</summary>
    public int NoticeCount => Selected?.OpenNoticeCount ?? 0;
    /// <summary>Reports the selected pair's known configuration and notice state, not an inferred transfer outcome.</summary>
    public string PairState => DesktopText.Get(Selected == null ? "NoPairSelected" : NoticeCount > 0 || Selected.Problem != null ? "NeedsAttentionTab" : Selected.Paused ? "Paused" : !Selected.Enabled ? "NotRunningLabel" : "ReadyLabel");
    /// <summary>The selected pair's reported last Repair time, or the no-repair label.</summary>
    public string LastFinish => DateTimeOffset.TryParse(Selected?.LastRepairFinish, out var end) ? end.ToLocalTime().ToString("g") : DesktopText.Get("NeverRepair");
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output, value); }
    /// <summary>Requests a terminal Repair for the selected pair.</summary>
    public AsyncRelayCommand Sync { get; }
    /// <summary>Requests Repair for each enabled pair and displays each terminal outcome.</summary>
    public AsyncRelayCommand SyncAll { get; }
    /// <summary>Requests a pause for the selected pair.</summary>
    public AsyncRelayCommand Pause { get; }
    /// <summary>Requests resumption for the selected pair.</summary>
    public AsyncRelayCommand Resume { get; }
    /// <summary>Opens the selected pair in the pair editor.</summary>
    public AsyncRelayCommand PairsPage { get; }
    /// <summary>Opens the Runs page for the selected pair.</summary>
    public AsyncRelayCommand RunsPage { get; }
    /// <summary>Opens the selected pair's notices.</summary>
    public AsyncRelayCommand NoticesPage { get; }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh() { if (Selected == null || !Pairs.Contains(Selected)) Selected = Pairs.FirstOrDefault(); var reply = host.Execute("pairs list"); Output = !reply.Succeeded || Pairs.Count == 0 ? HostOutcomeText.Display(reply) : string.Empty; OnPropertyChanged(nameof(Pairs)); NotifySelectedFacts(); }
    private void NotifySelectedFacts() { OnPropertyChanged(nameof(NoticeCount)); OnPropertyChanged(nameof(LastFinish)); OnPropertyChanged(nameof(PairState)); }
    private void Run(string spelling) { if (Selected is {} p) { Output = HostOutcomeText.Display(host.ForPair(spelling, p.Id)); NotifySelectedFacts(); } }

}
