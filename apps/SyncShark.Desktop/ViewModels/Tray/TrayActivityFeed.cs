using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Tray;

internal sealed class TrayActivityFeed : IDisposable
{
    private readonly TrayViewModel tray;
    private readonly IHostClient? _host;
    private readonly IUiDispatcher _dispatcher;
    private string? activityRun;
    private readonly FreshnessGate feedReads;
    private readonly ObservableCollection<RunLineRowViewModel> history = [];
    private Action<RunLine>? appendLine;
    private DateTime feedDay;

    internal TrayActivityFeed(TrayViewModel tray, IHostClient? host, IUiDispatcher dispatcher)
    {
        this.tray = tray;
        _host = host;
        _dispatcher = dispatcher;
        feedReads = new(dispatcher);
        Activity = CollectionViewSource.GetDefaultView(history);
        Activity.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RunLineRowViewModel.Day)));
        Activity.SortDescriptions.Add(new SortDescription(nameof(RunLineRowViewModel.At), ListSortDirection.Descending));
    }

    internal ICollectionView Activity { get; }
    internal bool Open { get; private set; }

    internal bool SelectRun(IReadOnlyCollection<PairInfo> scoped)
    {
        var active = scoped.Where(p => p.CurrentLog != null).MaxBy(p => (p.Phase is not (null or "Idle"), p.LastEndedFull?.EndTime))?.CurrentLog
            ?? (scoped.Select(p => p.RunningFull).FirstOrDefault(s => s != null) is {} repair ? repair.Log : null);
        bool changed = activityRun != active;
        activityRun = active;
        return changed;
    }

    internal void SetFeedOpen(bool open)
    {
        Open = open;
        RefreshFeed();
    }

    internal void RefreshFeed()
    {
        var generation = feedReads.Advance();
        if (_host is LiveHost live) live.Follow(live.Activity,null);
        appendLine = null;
        history.Clear();
        tray.FeedError = null;
        tray.Reading = false;
        // Changing the notice search already refreshes its preview.
        if (tray.Notices is {} notices)
        {
            if (notices.Search != tray.Search) notices.Search = tray.Search;
            else notices.Refresh();
        }
        if (!Open || tray.IsUpdating) return;
        if (!tray.HostUsable || (tray.ShowingNotices ? tray.Notices == null : _host == null)) tray.FeedError = DesktopText.Get("Unavailable");
        else if (!tray.ShowingNotices) { tray.Reading=true; _ = ReadFeed(generation); }
    }

    private async Task ReadFeed(long generation)
    {
        try
        {
            feedDay = tray.Clock.GetLocalNow().Date; var (since, until) = ActivityFilter.Bounds(feedDay, ActivityFilter.Days(tray.Period));
            foreach (var pair in tray.Pairs.Where(p => tray.Chosen(p.PairId)).ToArray())
            {
                var openPair = tray.OpenPairCommand(pair); var option = new PairOption(pair.PairId,pair.Name,tray.HasFixtureData);
                var stopped = await feedReads.ReadLogsAsync(_host!,generation,pair.PairId,since,log =>
                {
                    var projection=new ActivityHistory<RunLineRowViewModel>(log.Current,tray.Choices.Matches);
                    Func<RunLine,RunHistory?,RunLineRowViewModel> create=(shown,run)=>new(shown,option,run);
                    Func<RunLineRowViewModel,bool> ready=row=>{
                        if(!row.Matches(tray.Search)) return false;
                        row.OpenPairCommand=openPair;row.WithPathActions(pair.Status.Definition,tray.External);return true;
                    };
                    void Accept(RunLine line)=>projection.Accept(line,tray.Show,since,until,history,RunsViewModel.DisplayLimit,r=>r.Line,create,ready);
                    if(log.Log==activityRun) appendLine=Accept;
                    return feedReads.ReadHistoryAsync(_host!,generation,ActivityFilter.PeriodRead(pair.PairId,log.Log,tray.Show,since,until),(result,lines) => {
                        if (!result.IsOk()) tray.FeedError = result.ShownReason() ?? result.Status;
                        foreach (var line in lines) Accept(line);
                    }, atEnd: _host is LiveHost live && log.Log==activityRun ? (position,ordinal) => {
                        live.Activity.Select(log.Log,position,ordinal);
                        live.Follow(live.Activity,e=>OnLiveLinesReceived(live,e));
                    } : null);
                });
                if (!feedReads.IsCurrent(generation)) return;
                if (stopped != null) tray.FeedError = stopped.ShownReason() ?? stopped.Status;
            }
        }
        catch (Exception e) { if (feedReads.IsCurrent(generation)) tray.FeedError = e.Message; }
        finally { if(feedReads.IsCurrent(generation)) tray.Reading = false; }
    }

    /// <summary>Stops listening to live lines.</summary>
    public void Dispose()
    {
        feedReads.Advance(); tray.Notices?.StopPreview();
        if (_host is LiveHost live) live.Follow(live.Activity,null);
        if (_host != null) _host.LiveLinesReceived -= OnLiveLinesReceived;
    }

    internal void OnLiveLinesReceived(object? sender, LiveLinesEventArgs e)
    {
        _dispatcher.Invoke(() => {
            if (!Open || tray.ShowingNotices || activityRun != e.RunId) return;
            // The read holds one day's period; a new local day reads again rather than drop that day's lines.
            if (feedDay != tray.Clock.GetLocalNow().Date) { RefreshFeed(); return; }
            if(e.Error!=null) { tray.FeedError=e.Error; return; }
            foreach(var line in e.Lines) appendLine?.Invoke(line);
        });
    }
}
