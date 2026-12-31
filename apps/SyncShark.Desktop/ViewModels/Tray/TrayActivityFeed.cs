using System.ComponentModel;
using System.Windows.Data;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Tray;

/// <summary>The flyout's Activity list: one host page of the chosen filters, its working files and the lines of one followed log.</summary>
internal sealed class TrayActivityFeed : IDisposable
{
    private readonly IHostClient? host;
    private readonly IStructuredHost? commands;
    private readonly IUiDispatcher dispatcher;
    private readonly ActivityRows rows;
    private readonly Func<TrayFeedInput?> input;
    private readonly Action changed;
    private readonly int take;
    private readonly FreshnessGate reads;
    private readonly List<HistoryRow> history = [];
    private ActivityRequest? opened;
    private string? followed;
    private Action<RunLine>? append;
    private CancellationTokenSource? sampling;
    private HistoryRow[] display = [];
    private bool moreWork, readFailed, tailFailed, samplingFailed;

    internal TrayActivityFeed(IHostClient? host, IUiDispatcher dispatcher, IStructuredHost? commands,
        ActivityRows rows, Func<TrayFeedInput?> input, Action changed, int take)
    {
        this.host = host; this.commands = commands; this.dispatcher = dispatcher; this.rows = rows; this.input = input; this.changed = changed; this.take = take;
        reads = new(dispatcher);
        Activity = CollectionViewSource.GetDefaultView(rows.Shown);
        Activity.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RunLineRowViewModel.Day)));
        if (host != null) host.LiveLinesReceived += Deliver;
    }

    internal ICollectionView Activity { get; }
    internal bool Reading { get; private set; }
    /// <summary>Whether some of the shown history, or its live end, could not be read.</summary>
    internal bool Unreadable => readFailed || tailFailed || samplingFailed;

    /// <summary>Whether the shown pairs now ask for another log than the followed one.</summary>
    internal bool RunChanged => input() is {} now && SelectRun(now) != followed;

    // The log to follow comes from the chosen pairs only: another pair's log would leave the filtered pair's new files out.
    private static string? SelectRun(TrayFeedInput now)
    {
        var chosen = now.Pairs.Where(p => ActivityReader.Selected(now.Selection, p.Definition)).ToArray();
        return chosen.Where(p => p.CurrentLog != null).MaxBy(p => (p.Phase is not (null or nameof(global::SyncShark.Core.Contracts.PairPhase.Idle)), p.LastEndedFull?.EndTime))?.CurrentLog
            ?? chosen.Select(p => p.RunningFull).FirstOrDefault(s => s != null)?.Log;
    }

    /// <summary>Reads the chosen filters' newest rows in one request; rows of an unchanged selection stay until the reply.</summary>
    internal void Load()
    {
        Pause();
        history.Clear();
        readFailed = tailFailed = samplingFailed = false;
        var now = input();
        if (now == null || !ActivityReader.SameSelection(opened, now.Selection)) { display = []; moreWork = false; }
        opened = now?.Selection;
        followed = now == null ? null : SelectRun(now);
        Reading = now != null;
        Show();
        if (now == null) return;
        var generation = reads.Generation;
        _ = reads.ApplyAsync(generation, async ct => {
            var reply = await commands!.StreamAsync(HostMethods.For<ActivityRequest>(), now.Selection, static _ => Task.CompletedTask, ct);
            return (Reply: reply, Page: reply.IsOk() || reply.Status == ApiResult.Faults.Partial ? ApiExchange.Optional<ActivityPage>(reply) : null);
        }, read => Accept(now, read.Reply, read.Page), cancellationToken: reads.Token, onError: error => { LogFiles.Report(nameof(TrayActivityFeed), error); Reading = false; readFailed = true; Show(); });
        FollowFiles();
    }

    /// <summary>Stops reading and following while the list is hidden; its rows stay for the next opening.</summary>
    internal void Pause()
    {
        reads.Advance();
        append = null;
        Reading = false;
        if (host is LiveHost live) live.Logs.Follow(live.Logs.Activity, null);
    }

    private void Accept(TrayFeedInput now, ApiResult reply, ActivityPage? page)
    {
        Reading = false;
        readFailed = page == null || page.Next.Positions!.Any(p => p.Fault != null) || reply.Reason != null;
        if (page == null) { Show(); return; }
        history.AddRange(page.Rows);
        Follow(now, page);
        Show();
    }

    private void Follow(TrayFeedInput now, ActivityPage page)
    {
        if (page.Next.Positions!.FirstOrDefault(p => p.Log == followed && p.Fault == null) is not {} position) return;
        var (query, name) = (now.Selection.Query, now.Pairs.First(p => p.Definition.Id == position.Pair).Definition.Name);
        var matches = ActivityReader.Matches(query.Search, DesktopText.Device, DesktopText.Bin);
        var projection = new ActivityHistory<HistoryRow>(true, item => ActivityMatch.Matches(item, query.Operations, query.Types));
        HistoryRow Create(RunLine line, RunHistory? run) => new(line, run, name);
        // The projection must know the starts already shown, so that their ends replace them.
        foreach (var start in page.Rows.Where(r => r.Line.Log == followed && r.Run?.Outcome == RunHistory.Running))
            projection.Project(start.Line, query.Show, Create, history, r => r.Line, out _);
        append = line => projection.Accept(line, query.Show, query.Since, query.Until, history, take, r => r.Line, Create,
            row => matches(row.Line, row.Run, row.PairName));
        if (host is not LiveHost live) return;
        // Line numbers continue from the page's byte positions, so a new line can never share a shown row's key.
        live.Logs.Activity.Select(new(position.Pair, position.Log, ShowFiles: true), position.Forward, position.Forward);
        live.Logs.Follow(live.Logs.Activity, e => Deliver(live, e));
    }

    private void Deliver(object? sender, LiveLinesEventArgs e) => dispatcher.Invoke(() => {
        if (append == null || followed != e.RunId || Reopened()) return;
        tailFailed = e.Error != null; // The next delivered page ends a failure of the followed log.
        foreach (var line in e.Lines) append(line);
        Show();
    });

    // A new local day changes the selection by itself; the list is then read again.
    private bool Reopened()
    {
        if (input() is not {} now || ActivityReader.SameSelection(opened, now.Selection)) return false;
        Load();
        return true;
    }

    /// <summary>Keeps the working files of the shown selection current about once a second.</summary>
    internal void FollowFiles()
    {
        if (commands == null || Reopened()) return;
        _ = ActivityProgress.FollowProgress(ref sampling, reads.Token, () => {
            var now = input();
            return (now == null ? null : opened, now?.Pairs ?? [], take, now?.Viewport.First ?? 0, now?.Viewport.Count ?? 0, samplingFailed ? null : display, null, moreWork);
        }, commands.Call, (work, _, more) => {
            samplingFailed = false;
            moreWork = more;
            Show(work);
        }, () => { samplingFailed = true; changed(); });
    }

    private void Show(HistoryRow[]? work = null)
    {
        // While an unchanged selection is read again its rows are kept, although the new history is still empty.
        if (!Reading) display = ActivityReader.Display(work ?? display, history, take, moreWork);
        else if (work != null) display = [.. work, .. display.SkipWhile(r => r.Line.IsWorking)];
        rows.Update(display, input()?.Pairs ?? []);
        changed();
    }

    /// <summary>Stops reading and listening.</summary>
    public void Dispose()
    {
        Pause();
        if (host != null) host.LiveLinesReceived -= Deliver;
    }
}
