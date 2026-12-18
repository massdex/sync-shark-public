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

namespace SyncShark.Android.Screens;

/// <summary>Maintains the visible Activity window, its reading position and live log subscriptions.</summary>
internal sealed class ActivityScreen(Main ui, HistoryPage queryState, CancellationToken token) : ActivityView
{
    private SemaphoreSlim readGate => queryState.memory.Gate;
    private readonly Dictionary<(string Pair, string Log), CancellationTokenSource> watches = [];
    private long? generation;
    private ActivityPage page => queryState.memory.Reading.Page;
    private ActivityPage working;
    private CancellationTokenSource sampling;
    private List<long> displaced=>queryState.memory.Reading.Displaced;
    internal bool Attached=>generation!=null;
    internal void ResetSample() {
        sampling?.Cancel(); working=null;
        if(page!=null) adapter.Update(list,page.Rows,page.Next);
    }
    internal void Unavailable() {
        generation=null; ResetSample();
        foreach(var watch in watches.Values.ToArray()) watch.Cancel();
        watches.Clear();
    }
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
        Build(ui, queryState, token, (_, _) => ui.Run(() => ReadPage(() => retryRequest, token, retry: true), token));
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
            bool files=ScrollWorking(down);
            if (list.GetChildAt(0) is not {} row || !files && (down ? !page.OlderAvailable : queryState.memory.Reading.Above.Count == 0)) return false;
            int offscreen = down ? list.FirstVisiblePosition : adapter.Count - list.LastVisiblePosition - 1;
            int stride = row.Height > 0 ? row.Height : 1;
            int overlap = adapter.Count > 1 ? adapter.Count - 1 : 1;
            int demand = offscreen > 0 ? offscreen : Math.Min(overlap, (int)Math.Ceiling(Math.Abs(delta) / stride));
            moving = false;
            busy = true;
            ui.Run(async () => {
                try {
                    if(files) { await Sample(down ? demand : -demand,token); return; }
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

    private bool ScrollWorking(bool down) => queryState.memory.Reading.Above.Count==0 && (down ? working?.Rows.Length>0 : displaced.Count>0);

    internal void Open()
    {
        BuildView();
        queryState.HostChanged();
    }

    internal void HostChanged(long value)
    {
        if (token.IsCancellationRequested || ui.Snapshot.Items == null) return;
        bool initial=generation==null;
        generation=value;
        if(initial) ui.Run(async()=>{
            await queryState.memory.Pending.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if(generation!=null) Paint(queryState.memory.Reading.Request);
        },token);
        else if(page!=null) Paint();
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
                queryState.memory.Reading = default;
                sent = new(ActivityRead.Open, sent.Query, sent.Account, sent.Pair, sent.DetailLog);
                result = await Request(sent);
                ct.ThrowIfCancellationRequested();
            }
            try { queryState.memory.AcceptPage(sent, result, retry); Paint(sent); }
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
            return await HistoryMemory.Request(input,ct,output => Task.Factory.StartNew(() => {
                ct.ThrowIfCancellationRequested();
                var day=output.GetDateTime(); previous.Text=day.ToShortDateString();
                previous.Tag=Java.Lang.Long.ValueOf(day.Ticks); previous.Visibility=ViewStates.Visible;
            },ct,TaskCreationOptions.None,scheduler));
        }
    }

    private void Followed(ActivityRequest sent)
    {
        if (queryState.memory.Reading.Above.Count != 0 || displaced.Count != 0) return;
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
                if (!ct.IsCancellationRequested && generation!=null) Paint();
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

    private async Task Sample(int move,CancellationToken ct) {
        await readGate.WaitAsync(ct);
        try {
            if(page==null || queryState.memory.Reading.Above.Count!=0) return;
            var prior=working;
            // The ListView footer is not part of the activity window.
            (int,int) View() => (list.FirstVisiblePosition,Math.Min(list.ChildCount,adapter.Count-list.FirstVisiblePosition));
            var view=View();
            await ActivityReader.Sample(page.Next,ScreenHost.PageSize,view,q=>HistoryMemory.Request(q,ct),()=>queryState.Pairs,
                ()=>view==View() && generation!=null && ReferenceEquals(working,prior),
                sample=>{ working=sample; Paint(sample.Next,prior); },message=>ui.Message(message),ct,prior,displaced,move,page.Rows.Length);
        } finally { readGate.Release(); }
    }
    private void Paint(ActivityRequest sent = null,ActivityPage prior=null)
    {
        token.ThrowIfCancellationRequested();
        var names = queryState.Pairs.ToDictionary(p => p.Definition.Id, p => p.Definition.Name);
        var display=page;
        if (page != null) {
            bool executing=queryState.Pairs.Any(p=>(page.Next.Pair==null || p.Definition.Id==page.Next.Pair) && ActivityReader.Executing(p));
            bool active=queryState.memory.Reading.Above.Count==0 && ActivityReader.Eligible(page.Next.Query) && executing;
            bool clear=!active && working!=null;
            if(!active) working=null;
            if(!executing) displaced.Clear();
            bool renamed = false;
            for (int i = 0; i < page.Rows.Length; i++) {
                var row = page.Rows[i];
                if (names.TryGetValue(row.Line.Pair, out var name) && name != row.PairName) {
                    page.Rows[i] = row with { PairName = name };
                    renamed = true;
                }
            }
            ref var saved = ref queryState.memory.Reading;
            var rows=working==null ? page.Rows : ActivityReader.AcceptProgress(working,page.Rows,ScreenHost.PageSize,row=>row,sent?.Action==ActivityRead.Progress ? displaced : null,prior);
            display=page with { Rows=rows };
            if (sent != null || renamed || clear) (saved.First, saved.Top) = adapter.Update(list, rows, sent ?? page.Next);
            if (saved.Above.Count != 0 || displaced.Count != 0 || sent?.Action == ActivityRead.Open) {
                foreach (var watch in watches.Values.ToArray()) watch.Cancel();
                watches.Clear();
            }
            Followed(sent);
            ActivityReader.FollowProgress(ref sampling,active,token,ct=>Sample(0,ct));
        }
        ShowStatus(display, retryRequest, watches, names);
    }
}
