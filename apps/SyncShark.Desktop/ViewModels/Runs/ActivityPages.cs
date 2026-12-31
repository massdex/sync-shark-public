using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>Requests the host pages of one Activity selection, keeps only the accepted window and lets its newest rows follow every chosen log that can still grow.</summary>
internal sealed class ActivityPages : IDisposable
{
    private readonly IStructuredHost commands;
    private readonly IActivityView view;
    private readonly int take;
    private readonly Func<((long Pieces, TextKey? Missing) History, IReadOnlyList<PairOption>? Names)> current;
    private ((long Pieces, TextKey? Missing) History, IReadOnlyList<PairOption>? Names) readAt;
    internal bool Behind => visible && !Reading && AtNewest && Opened is { Device: not null, DetailLog: null } && readAt != current();
    private readonly FreshnessGate gate;
    private List<HistoryKey> above = [];
    private ActivityPage? page;
    private ActivityRequest? retry;
    private readonly HashSet<(string Pair, string Log)> waits = [];
    private CancellationTokenSource following = new();
    private TaskCompletionSource? pending;
    private CancellationTokenSource? sampling;
    private long? before;
    private bool moreWork, visible = true;

    internal ActivityPages(IUiDispatcher dispatcher, IStructuredHost commands, IActivityView view, int take, Func<((long, TextKey?), IReadOnlyList<PairOption>?)> current)
    {
        this.commands = commands; this.view = view; this.take = take;
        this.current = current;
        gate = new(dispatcher);
    }

    internal HistoryRow[] Display { get; private set; } = [];
    internal ActivityState State { get; private set; }
    /// <summary>The newest day with older history, once the host reported one.</summary>
    internal DateTime? PreviousDay { get; private set; }
    /// <summary>Whether the reader's own read is running. It ends every wait first, so a page read for a wait does not count.</summary>
    internal bool Reading => pending != null && waits.Count == 0;
    internal bool Visible => visible;
    internal bool AtNewest => above.Count == 0 && before == null;
    /// <summary>The pairs whose logs are followed; none for recorded history only.</summary>
    internal IEnumerable<string> FollowedPairs => waits.Select(log => log.Pair);
    /// <summary>The selection the window was opened with.</summary>
    internal ActivityRequest? Opened => retry?.Action == ActivityRead.Open ? retry : page?.Next;

    internal void SetVisible(bool value)
    {
        if (visible == value) return;
        visible = value;
        if (visible) {
            if (Behind) _ = Load(keepRows: true);
            else if (!Reading) Follow();
            return;
        }
        sampling?.Cancel();
        if (page != null) Stop();
    }

    /// <summary>Reads the view's selection from its newest row; <paramref name="keepRows"/> keeps the shown rows until the reply.</summary>
    internal Task<bool> Load(bool keepRows = false)
    {
        var request = view.Selection;
        if (Opened?.Device != request?.Device || Opened?.Account != request?.Account) State = ActivityState.Shown;
        EndReads();
        above = [];
        page = null;
        retry = null;
        PreviousDay = null;
        before = null;
        moreWork = false;
        if (!keepRows || request == null) Display = [];
        if (request != null) return ReadPage(request);
        State = ActivityState.Shown;
        view.Changed();
        return Task.FromResult(false);
    }

    /// <summary>Repeats the failed read, or reads the failed logs of the window again.</summary>
    internal Task Retry() => ActivityClient.RetryRequest(page, retry) is { } request ? ReadPage(request) : Load();

    /// <summary>Brings an unchanged selection up to date after a status read; <paramref name="logs"/> says a current log or pair name changed.</summary>
    internal Task Refresh(bool logs)
    {
        if (page == null || page.Next.Device != null || Reading || !visible) return Task.CompletedTask;
        if (logs) Follow();
        else if (above.Count == 0) _ = Progress();
        return Task.CompletedTask;
    }

    internal Task<bool> Scroll(ActivityRead direction, int demand)
    {
        if (!visible || Reading || page == null || demand <= 0 ||
            !ActivityClient.CanScroll(page, Display, moreWork, before, above.Count, direction == ActivityRead.Older))
            return Task.FromResult(false);
        // Downloaded logs have no local waits. Read the current top, including new logs, instead of restoring its old keys.
        if (page.Next.Device != null && direction == ActivityRead.Newer && demand >= above.Count)
            return Load(keepRows: true);
        var request = ActivityClient.ScrollRequest(page.Next, direction, demand, above, Display, before);
        return request.Action == ActivityRead.Progress ? Progress(request) : ReadPage(request);
    }

    /// <summary>Stops every read and every wait; the shown rows stay.</summary>
    internal void Stop()
    {
        EndReads();
        view.Changed();
    }

    private void EndReads()
    {
        sampling?.Cancel();
        EndWaits();
        gate.Advance();
        pending = null;
    }

    /// <summary>Stops the reads and the waits.</summary>
    public void Dispose() => Stop();

    private Task<bool> Progress(ActivityRequest? move = null) => ActivityProgress.FollowProgress(ref sampling, gate.Token,
        () => (visible && above.Count == 0 ? page?.Next : null, view.Pairs, take, view.Viewport.First, view.Viewport.Count, State == ActivityState.Unreadable && ActivityClient.RetryRequest(page, retry) == null ? null : Display, before, moreWork), commands.Call,
        (work, boundary, more) => {
            bool moved = before != boundary, same = more == moreWork && State != ActivityState.Unreadable &&
                Display.TakeWhile(r => r.Line.IsWorking).Select(r => r.Line.DisplayKey).SequenceEqual(work.Select(r => r.Line.DisplayKey));
            before = boundary;
            moreWork = more;
            if (same) {
                Display = [.. work, .. Display.Skip(work.Length)];
                view.Sampled();
            } else if (page != null) Show(page, work);
            if (moved && !Reading) Follow();
        }, Unreadable, move);

    private void Unreadable()
    {
        State = ActivityState.Unreadable;
        view.Changed();
    }

    // Progress, cancellation and acceptance share a generation so an old read cannot update the new selection.
    private async Task<bool> ReadPage(ActivityRequest request, CancellationToken wait = default)
    {
        if (!wait.CanBeCanceled) {
            if (Reading) return false;
            EndReads();
        }
        var generation = gate.Generation;
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(wait, gate.Token);
        var read = pending = new TaskCompletionSource();
        if (request.Action == ActivityRead.Open) {
            retry = request;
            readAt = current();
            if (State != ActivityState.Unreadable || request.Device == null) State = ActivityState.Reading;
        }
        view.Changed();
        Task Earlier(System.Text.Json.JsonElement day) => gate.FinishReadAsync(generation, () => {
            if (scope.IsCancellationRequested || pending != read) return;
            PreviousDay = day.GetDateTime();
            view.Changed();
        });
        bool accepted = false;
        Task reopened = Task.CompletedTask;
        try {
            var (result, received) = await Fetch(request, Earlier, scope.Token);
            await gate.FinishReadAsync(generation, () => {
                if (pending != read) return;
                pending = null;
                if (scope.IsCancellationRequested) { view.Changed(); return; }
                if (ActivityClient.Reopened(request, result) is { } again) {
                    above = [];
                    page = null;
                    Display = [];
                    reopened = ReadPage(again);
                    return;
                }
                accepted = Accept(request, received, result);
                if (Behind) reopened = Load(keepRows: true);
                else Follow();
            });
        } finally { read.SetResult(); }
        await reopened;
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
        } catch (Exception error) { // Any other way out must also end the read, or Retry stays disabled.
            result = new(ApiResult.Faults.Unavailable, Reason: LogFiles.Report(nameof(ActivityPages), error));
        }
        return (result, received);
    }

    private bool Accept(ActivityRequest sent, ActivityPage? received, ApiResult? result)
    {
        if (!ActivityClient.AcceptRead(sent, received, result?.Reason, above, ref page, ref retry)) {
            if (sent.Growth != null) Show(page!);
            else Unreadable();
            return false;
        }
        if (sent.Action == ActivityRead.Open) {
            above = [];
            before = null;
        }
        if (above.Count != 0 || sent.Action == ActivityRead.Open) {
            Display = [];
            moreWork = false;
        }
        view.Accepted(result?.Refusal);
        Show(page!);
        return true;
    }

    private void Show(ActivityPage active, HistoryRow[]? work = null)
    {
        Display = ActivityReader.Display(work ?? Display, active.Rows, take, moreWork);
        PreviousDay = active.Next.PreviousDay;
        State = ActivityClient.RetryRequest(active, retry) != null ? ActivityState.Unreadable
            : Display.Length == 0 ? ActivityState.NoMatch : ActivityState.Shown;
        view.Changed();
    }

    // Every chosen log that can still grow has one wait. A closed log needs none, a marked one gets none before it was read again.
    private void Follow()
    {
        if (page is not { Next: var next } || next.Device != null || !visible) return;
        if (above.Count == 0) _ = Progress();
        if (!AtNewest || !(next.Query.Span?.IsRunning ?? next.Query.Until > view.Today)) EndWaits();
        else {
            var known = next.Positions!.ToDictionary(p => (p.Pair, p.Log));
            var logs = known.Values.Where(p => p.Current).Select(p => (p.Pair, p.Log));
            if (next.Query.Span == null) logs = logs.Union(view.Pairs.Where(f => f.CurrentLog != null && ActivityReader.Selected(next, f.Definition))
                .Select(f => (f.Definition.Id, f.CurrentLog!)));
            foreach (var log in logs.ToArray())
                if (!waits.Contains(log) && known.GetValueOrDefault(log) is null or { Closed: false, Fault: null }) _ = Wait(log.Pair, log.Log);
        }
        view.Changed();
    }

    // One token for all: a wait that goes on inside the cancellation finds itself ended too, and asks for nothing more.
    private void EndWaits()
    {
        waits.Clear();
        Interlocked.Exchange(ref following, new()).Cancel();
    }

    // One wait stays with its log from the accepted position to the log's proven end, over all its pages.
    private async Task Wait(string pair, string log)
    {
        var ct = following.Token;
        waits.Add((pair, log));
        bool failed = false;
        try {
            try {
                while (Position(pair, log) == null) await Grow(pair, log, null, ct);
                if (Position(pair, log) is { Closed: false, Fault: null })
                    await ActivityClient.FollowLog(pair, log, (watch, token) => LogReader.Wait(commands, watch, token), () => Position(pair, log)!.Forward,
                        (end, closed) => ReadThrough(pair, log, end, closed, ct), _ => failed = true, ct);
            } catch (Exception error) when (!ct.IsCancellationRequested) {
                LogFiles.Report(nameof(ActivityPages), error);
                failed = true;
            }
            if (failed) {
                await Settled(ct);
                ActivityClient.MarkFailed(ref page!, ref retry, pair, log);
                Show(page);
            }
        } catch (Exception) when (ct.IsCancellationRequested) {
            return; // Only a wait that was ended is silent.
        } finally {
            if (!ct.IsCancellationRequested) waits.Remove((pair, log));
        }
        view.Changed();
    }

    private async Task<bool> ReadThrough(string pair, string log, long end, bool closed, CancellationToken ct)
    {
        if (Position(pair, log) is { Fault: null } place && end > place.Forward) await Grow(pair, log, end, ct);
        if (closed) {
            await Settled(ct);
            ActivityClient.MarkClosed(ref page!, pair, log, end);
        }
        return Position(pair, log) is { Closed: false, Fault: null };
    }

    // A page being read replaces every position when it is accepted, so a wait reads and marks its log only between two pages.
    private async Task Settled(CancellationToken ct)
    {
        while (pending is { } read) {
            await read.Task;
            ct.ThrowIfCancellationRequested();
        }
    }

    private async Task Grow(string pair, string log, long? end, CancellationToken ct)
    {
        await Settled(ct);
        await ReadPage(page!.Next with { Action = ActivityRead.Newer, Growth = new(pair, log, end) }, ct);
        ct.ThrowIfCancellationRequested();
    }

    private HistoryPosition? Position(string pair, string log) => ActivityClient.Position(page!, pair, log);
}
