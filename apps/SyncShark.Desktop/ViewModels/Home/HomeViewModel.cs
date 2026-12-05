using Massdex.SyncShark.Desktop.ViewModels.SyncAll;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>Presents the selected pair's status and links Home actions to their target pages.</summary>
public sealed class HomeViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private PairInfo? selected;
    private string output = string.Empty;
    /// <summary>Binds Home actions and navigation to the supplied host and page callbacks.</summary>
    public HomeViewModel(IStructuredHost host, Action<string?> openPairs, Action<string?> openRuns, Action<string?> openNotices)
    {
        this.host = host; selected = host.Pairs.FirstOrDefault();
        Sync = Command(async () => { if(Selected is {} p) Output=await SyncAllCoordinator.Repair(host,p.Definition.Id,p.Definition.Name); }); Pause = Command(()=>PausePair(true)); Resume=Command(()=>PausePair(false));
        SyncAll = Command(async () => Output = await Massdex.SyncShark.Desktop.ViewModels.SyncAll.SyncAllCoordinator.RepairEnabledPairs(host));
        PairsPage = Command(() => openPairs(Selected?.Definition.Id)); RunsPage = Command(() => openRuns(Selected?.Definition.Id)); NoticesPage = Command(() => openNotices(Selected?.Definition.Id));
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IReadOnlyCollection<PairInfo> Pairs => host.Pairs;
    /// <summary>The currently selected target for the page's commands.</summary>
    public PairInfo? Selected { get => selected; set { if (SetProperty(ref selected, value)) NotifySelectedFacts(); } }
    /// <summary>The number of non-ignored notices for the selected pair.</summary>
    public long NoticeCount => Selected?.Notices ?? 0;
    /// <summary>Reports the selected pair's known configuration and notice state, not an inferred transfer outcome.</summary>
    public string PairState => DesktopText.Get(Selected == null ? "NoPairSelected" : NoticeCount > 0 || Selected.Definition.LastError != null ? "NeedsAttentionTab" : Selected.Definition.Rules.Paused ? "Paused" : !Selected.Definition.Enabled ? "NotRunningLabel" : "ReadyLabel");
    /// <summary>The selected pair's reported last Repair time, or the no-repair label.</summary>
    public string LastFinish => Selected?.LastSuccessfulFullEnd?.ToLocalTime().ToString("g") ?? DesktopText.Get(Selected?.HistoryReadable == true ? "NeverRepair" : "NotAvailableYet");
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
    public void Refresh() {
        var pairs = Pairs;
        var next = pairs.FirstOrDefault(p=>p.Definition.Id==selected?.Definition.Id) ?? pairs.FirstOrDefault();
        OnPropertyChanged(nameof(Pairs));
        selected = next;
        OnPropertyChanged(nameof(Selected));
        NotifySelectedFacts();
    }
    private void NotifySelectedFacts() { OnPropertyChanged(nameof(NoticeCount)); OnPropertyChanged(nameof(LastFinish)); OnPropertyChanged(nameof(PairState)); }
    private async Task PausePair(bool paused) { if (Selected is {} p) { Output = HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.setPaused",new SetPaused(paused,p.Definition.Id))); Refresh(); } }

}
