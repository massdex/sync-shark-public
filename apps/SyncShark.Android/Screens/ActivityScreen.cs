using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

/// <summary>Renders a shared history page and follows each selected current log while visible.</summary>
internal sealed class ActivityScreen(Main ui, HistoryPage queryState, CancellationToken token)
{
    private readonly SemaphoreSlim readGate = new(1, 1);
    private readonly Dictionary<(string Pair, string Log), CancellationTokenSource> watches = [];
    private ActivityRows adapter;
    private ListView list;
    private Button more, previous;
    private TextView status;
    private long? generation;
    private ActivityPage page;
    private ActivityRequest retryRequest {
        get => queryState.memory.Reading.Retry;
        set => queryState.memory.Reading.Retry = value;
    }

    internal void Saved()
    {
        if (token.IsCancellationRequested || page == null || list.IsLayoutRequested || list.GetChildAt(0) is not {} row) return;
        if (list.FirstVisiblePosition >= adapter.Count) return;
        queryState.memory.Reading.First = list.FirstVisiblePosition;
        queryState.memory.Reading.Top = row.Top;
    }

    internal void BuildView()
    {
        ui.StartPage(ui.GetString(Resource.String.activity),false);
        status=ui.Label(ClientText.Get(ClientKey.ActivityReading));
        list=new ListView(ui); ui.Page.AddView(list);
        more = new Google.Android.Material.Button.MaterialButton(ui) { Text = ClientText.Get(ClientKey.CheckAgain), Visibility = ViewStates.Gone };
        previous = new Google.Android.Material.Button.MaterialButton(ui) { Visibility = ViewStates.Gone };
        var footer = new LinearLayout(ui);
        footer.AddView(more);
        footer.AddView(previous);
        list.AddFooterView(footer,null,false);
        previous.Click += (_,_) => {
            if (token.IsCancellationRequested || previous.Tag is not Java.Lang.Long day) return;
            queryState.LastDay = new DateTime(day.LongValue());
            queryState.Changed();
        };
        more.Click += (_,_) => ui.Run(() => ReadPage(() => retryRequest, token, retry: true), token);
        adapter=new ActivityRows(ui,queryState,Detail);list.Adapter=adapter;
        Scroll();
    }

    // A layout or a selection restore isn't a scroll request. Only native input can cross an edge.
    private void Scroll()
    {
        float? y = null;
        var last = (First: 0, Top: 0);
        bool moving = false, busy = false;
        list.Touch += (_, e) => {
            e.Handled = false;
            var motion = e.Event;
            if (motion.ActionMasked == MotionEventActions.Move && y is {} from) Move(from - motion.GetY());
            y = motion.ActionMasked is MotionEventActions.Down or MotionEventActions.Move ? motion.GetY() : null;
        };
        list.ScrollStateChanged += (_, e) => {
            moving = e.ScrollState != ScrollState.Idle;
            last = (list.FirstVisiblePosition, list.GetChildAt(0)?.Top ?? 0);
        };
        list.Scroll += (_, e) => {
            var top = list.GetChildAt(0)?.Top ?? 0;
            if (moving && !list.IsLayoutRequested)
                Move(e.FirstVisibleItem == last.First ? last.Top - top : e.FirstVisibleItem - last.First);
            last = (e.FirstVisibleItem, top);
        };
        list.GenericMotion += (_, e) => e.Handled = e.Event.ActionMasked == MotionEventActions.Scroll && Move(-e.Event.GetAxisValue(Axis.Vscroll));
        list.KeyPress += (_, e) => e.Handled = e.Event.Action == KeyEventActions.Down && Move(e.KeyCode switch {
            Keycode.DpadDown or Keycode.PageDown or Keycode.MoveEnd => 1,
            Keycode.DpadUp or Keycode.PageUp or Keycode.MoveHome => -1,
            _ => 0
        });

        bool Move(float delta)
        {
            if (delta == 0 || busy || token.IsCancellationRequested || page == null || adapter.Count == 0 ||
                retryRequest?.Growth != null ||
                list.IsLayoutRequested || list.CanScrollVertically(Math.Sign(delta))) return false;
            bool down = delta > 0;
            if (list.GetChildAt(0) is not {} row || (down ? !page.OlderAvailable : queryState.memory.Reading.Above.Count == 0)) return false;
            int offscreen = down ? list.FirstVisiblePosition : adapter.Count - list.LastVisiblePosition - 1;
            int stride = Math.Max(1, row.Height);
            int demand = offscreen > 0 ? offscreen : Math.Min(Math.Max(1, adapter.Count - 1), (int)Math.Ceiling(Math.Abs(delta) / stride));
            moving = false;
            busy = true;
            ui.Run(async () => {
                try {
                    await ReadPage(() => {
                        var above = queryState.memory.Reading.Above;
                        if (down ? !page.OlderAvailable : above.Count == 0) return null;
                        return ActivityReader.ScrollRequest(page.Next, down ? ActivityRead.Older : ActivityRead.Newer, demand, above);
                    }, token);
                } finally { busy = false; }
            }, token);
            return true;
        }
    }

    internal void Open()
    {
        BuildView();
        if (ui.Snapshot.Generation is {} value) HostChanged(value);
    }

    internal void HostChanged(long value)
    {
        if (token.IsCancellationRequested || ui.Snapshot.Items is not {} pairs) return;
        var prior = queryState.Pairs;
        queryState.Pairs = pairs;
        var selected = queryState.Run?.GetString(nameof(RunLines.Pair)) ?? queryState.PairId;
        if (!ReferenceEquals(prior, Array.Empty<PairInfo>())) {
            bool Changed(string pair) {
                IEnumerable<(string, string)> Members(IEnumerable<PairInfo> items) => items.Select(p => p.Definition)
                    .Where(p => pair == null || p.Id == pair).Select(p => (p.Id, p.ConnectionId));
                return !Members(prior).ToHashSet().SetEquals(Members(pairs));
            }
            if (queryState.HasDetail && Changed(queryState.PairId)) queryState.memory.ParentReading = default;
            if (Changed(selected)) { queryState.Changed(); return; }
        }
        bool initial = generation == null;
        generation = value;
        if (initial) {
            var request = queryState.memory.Reading.Request;
            if (request == null && retryRequest != null) { Paint(); return; }
            ui.Run(() => ReadPage(() => request ?? Selection(), token), token);
        } else if (page != null) Paint();

        ActivityRequest Selection()
        {
            var (since, until) = ActivityFilter.Bounds(queryState.LastDay ?? DateTime.Today, queryState.Days);
            var span = queryState.Run;
            var run = span == null ? null : JsonSerializer.Deserialize<RunHistory>(span.GetString(nameof(RunHistory)));
            long? end = span?.ContainsKey(nameof(RunLines.End)) == true ? span.GetLong(nameof(RunLines.End)) : null;
            return new(ActivityRead.Open, new(since, until, queryState.Show, queryState.Search, [..queryState.Operations],
                [..queryState.Types], queryState.Scope, Span: run, SpanEnd: end), Pair: selected, DetailLog: span?.GetString(nameof(RunLines.Log)));
        }
    }

    // Request construction, progress and acceptance must stay under the same read gate to avoid committing a stale bookmark.
    private async Task ReadPage(Func<ActivityRequest> build, CancellationToken ct, bool retry = false)
    {
        await readGate.WaitAsync(ct);
        try {
            ct.ThrowIfCancellationRequested();
            var sent = build();
            if (sent == null) return;
            more.Enabled = false;
            var result = await Request(sent);
            ct.ThrowIfCancellationRequested();
            if (result.Status == ApiResult.Faults.Missing && sent.Action != ActivityRead.Open) {
                queryState.memory.Reading = (null, null, 0, 0, []);
                sent = new(ActivityRead.Open, sent.Query, sent.Account, sent.Pair, sent.DetailLog);
                result = await Request(sent);
                ct.ThrowIfCancellationRequested();
            }
            try { AcceptPage(sent, result, retry); }
            catch (JsonException) {
                retryRequest ??= sent;
                Paint();
                throw;
            }
        } finally {
            readGate.Release();
            if (!token.IsCancellationRequested) more.Enabled = true;
        }

        async Task<ApiResult> Request(ActivityRequest input)
        {
            var scheduler = TaskScheduler.FromCurrentSynchronizationContext();
            try {
                return await new ScreenHost(ct).Request(ScreenHost.Method(nameof(ActivityRequest)), input, output =>
                    Task.Factory.StartNew(() => {
                        ct.ThrowIfCancellationRequested();
                        var day = output.GetDateTime();
                        previous.Text = day.ToShortDateString();
                        previous.Tag = Java.Lang.Long.ValueOf(day.Ticks);
                        previous.Visibility = ViewStates.Visible;
                    }, ct, TaskCreationOptions.None, scheduler));
            } catch (Exception ex) when (ex is System.ComponentModel.WarningException or JsonException or
                InvalidOperationException or System.IO.IOException or UnauthorizedAccessException) {
                return new(ApiResult.Faults.Unavailable, Reason: ex.Message);
            }
        }
    }

    private void AcceptPage(ActivityRequest sent, ApiResult result, bool retry)
    {
        token.ThrowIfCancellationRequested();
        bool partial = result.Status == ApiResult.Faults.Partial;
        var accepted = result.IsOk() || partial ? ApiExchange.Optional<ActivityPage>(result) : null;
        ref var saved = ref queryState.memory.Reading;
        if (accepted == null || sent.Action != ActivityRead.Open && !ActivityReader.AcceptScroll(sent, accepted.Next, saved.Above)) {
            if (retryRequest?.Action != ActivityRead.Open) retryRequest = sent;
            Paint();
            return;
        }
        if (sent.Action == ActivityRead.Open) saved.Above = [];
        page = accepted;
        saved.Request = page.Next with { Action = ActivityRead.Newer };
        if (retry || sent.Action == ActivityRead.Open || retryRequest?.Prefix != null) retryRequest = null;
        else if (retryRequest?.Action == ActivityRead.Newer) retryRequest = saved.Request with { Growth = retryRequest.Growth };
        if (sent.Action == ActivityRead.Open && partial && result.Reason != null) retryRequest = sent;
        else if ((partial && retryRequest == null) || retryRequest?.Action == ActivityRead.Retry)
            retryRequest = page.Next with { Action = ActivityRead.Retry };
        Paint(sent);
    }

    private void Followed(ActivityRequest sent)
    {
        if (queryState.memory.Reading.Above.Count != 0) return;
        // Keep healthy logs live on a partial open, without restarting a failed subscription on a status change.
        if (retryRequest is { Prefix: null } && sent?.Action != ActivityRead.Open) return;
        if (page.Next.Query.Span is {} span) {
            if (span.Outcome == RunHistory.Running) Watch(page.Next.Pair, page.Next.DetailLog);
            return;
        }
        if (queryState.LastDay != null) return;
        // A rotated writer still owes its last flush until the host proves it closed.
        foreach (var pos in page.Next.Positions.Where(p => p.Current && !p.Closed)) Watch(pos.Pair, pos.Log);
        foreach (var p in queryState.Pairs)
            if (retryRequest == null && p.CurrentLog != null && (page.Next.Pair == null || page.Next.Pair == p.Definition.Id))
                Watch(p.Definition.Id, p.CurrentLog);
    }

    // Each log keeps one cancellation lifetime through its last delivered position, including the final close notification.
    private void Watch(string pair, string log)
    {
        var key = (pair, log);
        HistoryPosition Position() => page.Next.Positions.FirstOrDefault(p => p.Pair == pair && p.Log == log);
        if (watches.ContainsKey(key) || Position() is { Closed: true } or { Fault: not null }) return;
        var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct = stop.Token;
        watches.Add(key, stop);
        ui.Run(async () => {
            try {
                if (Position() == null) {
                    await ReadPage(() => Position() == null && queryState.Pairs.Any(p => p.Definition.Id == pair && p.CurrentLog == log)
                        ? page.Next with { Action = ActivityRead.Newer, Growth = new(pair, log) } : null, ct);
                    ct.ThrowIfCancellationRequested();
                    if (Position() is not { Closed: false, Fault: null }) return;
                }
                await ActivityReader.FollowLog(pair, log, generation.Value,
                    async (w, t) => ScreenHost.Value<Wake>(await new ScreenHost(t).Call(ScreenHost.Method(CommandKeys.HostWatch), w)),
                    () => Position().Forward, Through, _ => Failed(), ct);
            } catch (Exception ex) when (ex is System.ComponentModel.WarningException or JsonException or
                InvalidOperationException or System.IO.IOException or UnauthorizedAccessException) {
                Failed();
            } finally {
                if (watches.GetValueOrDefault(key) == stop) watches.Remove(key);
                stop.Dispose();
                if (!ct.IsCancellationRequested) Paint();
            }
        }, ct);

        void Failed()
        {
            if (!ct.IsCancellationRequested) retryRequest ??= queryState.memory.Reading.Request;
        }
        async Task<bool> Through(long end, bool closed)
        {
            await ReadPage(() => Position() is { Closed: false, Fault: null } source && end > source.Forward
                ? page.Next with { Action = ActivityRead.Newer, Growth = new(pair, log, end) } : null, ct);
            if (closed) await ReadPage(() => {
                if (Position() is { Closed: false, Fault: null } source && end == source.Forward) {
                    var positions = page.Next.Positions;
                    positions[Array.IndexOf(positions, source)] = source with { Closed = true };
                }
                return null;
            }, ct);
            ct.ThrowIfCancellationRequested();
            return !closed && Position() is { Closed: false, Fault: null } pos && pos.Forward >= end;
        }
    }

    private void Paint(ActivityRequest sent = null)
    {
        token.ThrowIfCancellationRequested();
        var names = queryState.Pairs.ToDictionary(p => p.Definition.Id, p => p.Definition.Name);
        if (page != null) {
            bool renamed = false;
            for (int i = 0; i < page.Rows.Length; i++) {
                var row = page.Rows[i];
                if (names.TryGetValue(row.Line.Pair, out var name) && name != row.PairName) {
                    page.Rows[i] = row with { PairName = name };
                    renamed = true;
                }
            }
            ref var saved = ref queryState.memory.Reading;
            if (sent != null || renamed) (saved.First, saved.Top) = adapter.Update(list, page.Rows, sent ?? page.Next);
            if (saved.Above.Count != 0 || sent?.Action == ActivityRead.Open) {
                foreach (var watch in watches.Values.ToArray()) watch.Cancel();
                watches.Clear();
            }
            Followed(sent);
            previous.Text = page.Next.PreviousDay?.ToShortDateString();
            if (page.Next.PreviousDay is {} day) previous.Tag = Java.Lang.Long.ValueOf(day.Ticks);
            previous.Visibility = page.Next.PreviousDay != null ? ViewStates.Visible : ViewStates.Gone;
        }
        status.Text = retryRequest != null ? ClientText.Get(ClientKey.ActivityUnreadable)
            : page == null ? ClientText.Get(ClientKey.ActivityReading)
            : page.Rows.Length == 0 && !page.OlderAvailable ? ClientText.Get(ClientKey.ActivityNoMatch)
            : watches.Count == 0 ? ClientText.Get(ClientKey.ActivitySnapshot)
            : ClientText.Format("ActivityFollowing", string.Join(", ", watches.Keys.Select(k => k.Pair).Distinct().Select(id => names[id])));
        status.Visibility=status.Text.Length==0?ViewStates.Gone:ViewStates.Visible;
        more.Visibility = retryRequest == null ? ViewStates.Gone : ViewStates.Visible;
    }
    private void Detail(HistoryRow row) {
        var line=row.Line; var run=row.Run;
        var dialog=DetailSheet.Create(ui,RunLineText.Title(line,run),out var body,out var actions);
        int gap=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        Field(ClientKey.ActivityOutcome,RunLineText.Subtitle(line,run,DeviceWords.Device,DeviceWords.Bin));
        Field(ClientKey.Pair,row.PairName);
        if(run!=null) Field(ClientKey.RunStarted,RunLineText.LocalTime(run.Start));
        Field(ClientKey.ActivityTime,RunLineText.LocalTime(line.At)); Field(ClientKey.ActivitySize,RunLineText.Size(line));
        Field(ClientKey.RelativePath,line.Event.Path); Field(ClientKey.ActivityDetails,RunLineText.Detail(line,run));
        void Field(ClientKey key,string value) {
            if(string.IsNullOrEmpty(value))return;
            var label=ui.Label(ClientText.Get(key),body); label.SetPadding(0,gap,0,0);
            label.SetTextAppearance(Resource.Style.ActivityMetadata);
            var primary=ui.Label(value,body); primary.SetTextAppearance(Resource.Style.TextAppearance_Material3_BodyMedium); primary.SetTextIsSelectable(true);
        }
        if (run != null) { var events = new Google.Android.Material.Button.MaterialButton(ui) {Text=ui.GetString(Resource.String.run_events)};
            actions.AddView(events); events.Click+=(_,_)=>{dialog.Dismiss();queryState.DrillDown(line,run);}; }
        dialog.Show();
    }
}
