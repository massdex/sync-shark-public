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
    private readonly FreshnessGate gate;
    private List<HistoryKey> above = [];
    private ActivityPage? page;
    private ActivityRequest? retry;
    private readonly Dictionary<(string Pair, string Log), CancellationTokenSource> waits = [];
    private TaskCompletionSource? pending;
    private CancellationTokenSource? sampling;
    private long? before;
    private bool moreWork, visible = true;

    internal ActivityPages(IUiDispatcher dispatcher, IStructuredHost commands, IActivityView view, int take)
    {
        this.commands = commands; this.view = view; this.take = take;
        gate = new(dispatcher);
    }

    internal HistoryRow[] Display { get; private set; } = [];
    internal ActivityState State { get; private set; }
    /// <summary>The newest day with older history, once the host reported one.</summary>
    internal DateTime? PreviousDay { get; private set; }
    /// <summary>Whether the reader's own read is running. It ends every wait first, so a page read for a wait does not count.</summary>
    internal bool Reading => pending != null && waits.Count == 0;
    internal bool Visible => visible;
    /// <summary>The pairs whose logs are followed; none for recorded history only.</summary>
    internal IEnumerable<string> FollowedPairs => waits.Keys.Select(log => log.Pair);
    /// <summary>The selection the window was opened with.</summary>
    internal ActivityRequest? Opened => retry?.Action == ActivityRead.Open ? retry : page?.Next;

    internal void SetVisible(bool value)
    {
        if (visible == value) return;
        visible = value;
        if (visible) { if (!Reading) Follow(); return; }
        sampling?.Cancel();
        if (page != null) Stop();
    }

    /// <summary>Reads the view's selection from its newest row; <paramref name="keepRows"/> keeps the shown rows until the reply.</summary>
    internal Task Load(bool keepRows = false)
    {
        Stop();
        above = [];
        page = null;
        retry = null;
        PreviousDay = null;
        before = null;
        moreWork = false;
        var request = view.Selection;
        if (!keepRows || request == null) Display = [];
        if (request != null) return ReadPage(request);
        State = ActivityState.Shown;
        view.Changed();
        return Task.CompletedTask;
    }

    /// <summary>Repeats the failed read, or reads the failed logs of the window again.</summary>
    internal Task Retry() => retry is { } request ? ReadPage(request)
        : page?.Next.Positions!.Any(p => p.Fault != null) == true ? ReadPage(page.Next with { Action = ActivityRead.Retry }) : Load();

    /// <summary>Brings an unchanged selection up to date after a status read; <paramref name="logs"/> says a current log or pair name changed.</summary>
    internal Task Refresh(bool logs)
    {
        if (page == null || Reading || !visible) return Task.CompletedTask;
        if (logs) Follow();
        else if (above.Count == 0) _ = Progress();
        return Task.CompletedTask;
    }

    internal Task<bool> Scroll(ActivityRead direction, int demand)
    {
        if (!visible || Reading || page == null || demand <= 0 ||
            !ActivityReader.CanScroll(page, Display, moreWork, before, above.Count, direction == ActivityRead.Older))
            return Task.FromResult(false);
        var request = ActivityReader.ScrollRequest(page.Next, direction, demand, above, Display, before);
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
        waits.Clear();
        gate.Advance(); // Its token also ends the waits.
        pending = null;
    }

    /// <summary>Stops the reads and the waits.</summary>
    public void Dispose() => Stop();

    private Task<bool> Progress(ActivityRequest? move = null) => ActivityReader.FollowProgress(ref sampling, gate.Token,
        () => (visible && above.Count == 0 ? page?.Next : null, view.Pairs, take, view.Viewport.First, view.Viewport.Count, Display, before, moreWork), commands.Call,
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
            State = ActivityState.Reading;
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
                if (ActivityReader.Reopened(request, result) is { } again) {
                    above = [];
                    page = null;
                    Display = [];
                    reopened = ReadPage(again);
                    return;
                }
                accepted = Accept(request, received, result);
                Follow();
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
        bool listing = retry?.Action == ActivityRead.Open && sent.Action != ActivityRead.Open;
        if (received == null || !ActivityReader.AcceptScroll(sent, received.Next, above)) {
            if (sent.Growth is { } growth) {
                Fail(growth.Pair, growth.Log, growth.End);
                return false;
            }
            // A failed Retry leaves its logs marked, so the next one asks for them again.
            if (!listing && sent.Action != ActivityRead.Retry) retry = sent;
            Unreadable();
            return false;
        }
        if (sent.Action == ActivityRead.Open) {
            above = [];
            before = null;
        }
        if (!listing) retry = sent.Action == ActivityRead.Open && result?.Reason != null ? sent : null;
        if (above.Count != 0 || sent.Action == ActivityRead.Open) {
            Display = [];
            moreWork = false;
        }
        page = received;
        view.Accepted();
        Show(received);
        return true;
    }

    private void Show(ActivityPage active, HistoryRow[]? work = null)
    {
        Display = ActivityReader.Display(work ?? Display, active.Rows, take, moreWork);
        PreviousDay = active.Next.PreviousDay;
        State = retry != null || active.Next.Positions!.Any(p => p.Fault != null) ? ActivityState.Unreadable
            : Display.Length == 0 ? ActivityState.NoMatch : ActivityState.Shown;
        view.Changed();
    }

    // Every chosen log that can still grow has one wait. A closed log needs none, a marked one gets none before it was read again.
    private void Follow()
    {
        if (page is not { Next: var next } || !visible) return;
        if (above.Count == 0) _ = Progress();
        if (above.Count != 0 || before != null || !(next.Query.Span?.IsRunning ?? next.Query.Until > view.Today)) EndWaits();
        else {
            var known = next.Positions!.ToDictionary(p => (p.Pair, p.Log));
            var logs = known.Values.Where(p => p.Current).Select(p => (p.Pair, p.Log));
            if (next.Query.Span == null) logs = logs.Union(view.Pairs.Where(f => f.CurrentLog != null && ActivityReader.Selected(next, f.Definition))
                .Select(f => (f.Definition.Id, f.CurrentLog!)));
            foreach (var log in logs.ToArray())
                if (!waits.ContainsKey(log) && known.GetValueOrDefault(log) is null or { Closed: false, Fault: null }) _ = Wait(log.Pair, log.Log);
        }
        view.Changed();
    }

    private void EndWaits()
    {
        var ended = waits.Values.ToArray();
        waits.Clear();
        foreach (var wait in ended) wait.Cancel();
    }

    // One wait stays with its log from the accepted position to the log's proven end, over all its pages.
    private async Task Wait(string pair, string log)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(gate.Token);
        var ct = stop.Token;
        waits.Add((pair, log), stop);
        bool failed = false;
        try {
            try {
                if (Position(pair, log) == null) await Grow(pair, log, null, ct);
                if (Position(pair, log) is { Closed: false, Fault: null })
                    await ActivityReader.FollowLog(pair, log, 0, Ask, () => Position(pair, log)!.Forward,
                        (end, closed) => ReadThrough(pair, log, end, closed, ct), _ => failed = true, ct);
            } catch (Exception error) when (!ct.IsCancellationRequested) {
                LogFiles.Report(nameof(ActivityPages), error);
                failed = true;
            }
            if (failed) {
                await Settled(ct);
                Fail(pair, log);
            }
        } catch (Exception) when (ct.IsCancellationRequested) {
            return; // Only a wait that was ended is silent.
        } finally {
            if (waits.GetValueOrDefault((pair, log)) == stop) waits.Remove((pair, log));
        }
        view.Changed();
    }

    private async Task<Wake> Ask(Watch watch, CancellationToken ct)
    {
        var reply = await commands.Call(HostMethods.HostWatch, watch with { FollowActivity = false }, ct);
        ct.ThrowIfCancellationRequested();
        if (!reply.IsOk()) throw FolderChangeText.Unusable(reply.Status);
        return ApiExchange.Optional<Wake>(reply) ?? throw FolderChangeText.Unusable(ApiResult.Faults.Malformed);
    }

    // A log is finished only when the window holds everything up to its proven last record.
    private async Task<bool> ReadThrough(string pair, string log, long end, bool closed, CancellationToken ct)
    {
        if (end > Position(pair, log)!.Forward) await Grow(pair, log, end, ct);
        if (closed) await Settled(ct);
        if (closed && Position(pair, log) is { Fault: null } last && last.Forward == end) Place(last with { Closed = true });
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

    private HistoryPosition? Position(string pair, string log) => page!.Next.Positions!.FirstOrDefault(p => p.Pair == pair && p.Log == log);

    private void Place(HistoryPosition position) => page = page! with { Next = page.Next with { Positions =
        [.. page.Next.Positions!.Where(p => (p.Pair, p.Log) != (position.Pair, position.Log)), position] } };

    // The failure stays with its log: Retry reads from the last accepted record to the boundary that could not be read.
    // A wait that failed knows no boundary, so its range is empty; a log never read is captured from its end.
    private void Fail(string pair, string log, long? end = null)
    {
        var place = Position(pair, log) ?? new(pair, log, null, 0, 0, Current: true);
        Place(place with { Fault = ApiResult.Faults.Unavailable, FailedRead = place.End == null ? new(pair, log, Older: new())
            : new(pair, log, place.Forward, true, end ?? place.Forward) });
        // A failed move still holds the positions from before this mark.
        if (retry?.Action != ActivityRead.Open) retry = null;
        Show(page!);
    }
}
