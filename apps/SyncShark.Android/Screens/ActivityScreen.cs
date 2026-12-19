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
    private CancellationTokenSource sampling;
    private HistoryRow[] display=[];
    private bool moreWork;
    private readonly Dictionary<(string Pair, string Log), CancellationTokenSource> watches = [];
    private long? generation;
    private ActivityPage page=>queryState.memory.Reading.Page;
    private ActivityRequest retryRequest {
        get => queryState.memory.Reading.Retry;
        set => queryState.memory.Reading.Retry = value;
    }

    internal void Saved()
    {
        if (token.IsCancellationRequested || page == null || list.IsLayoutRequested || list.GetChildAt(0) is not {} row) return;
        if (list.FirstVisiblePosition >= adapter.Count) return;
        queryState.memory.Reading.First = adapter[list.FirstVisiblePosition].Line.DisplayKey;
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
            var saved=queryState.memory.Reading;
            if (list.GetChildAt(0) is not {} row || !ActivityReader.CanScroll(page,display,moreWork,saved.Before,saved.Above.Count,down)) return false;
            int offscreen = down ? list.FirstVisiblePosition : adapter.Count - list.LastVisiblePosition - 1;
            int stride = Math.Max(1, row.Height);
            int demand = offscreen > 0 ? offscreen : Math.Min(Math.Max(1, adapter.Count - 1), (int)Math.Ceiling(Math.Abs(delta) / stride));
            moving = false;
            busy = true;
            ui.Run(async () => {
                try {
                    sampling?.Cancel();
                    await ReadPage(()=>ActivityReader.CanScroll(page,display,moreWork,saved.Before,saved.Above.Count,down)
                        ? ActivityReader.ScrollRequest(page.Next,down?ActivityRead.Older:ActivityRead.Newer,demand,saved.Above,display,saved.Before):null,token);
                } finally { busy = false; }
            }, token);
            return true;
        }
    }

    internal void HostChanged(long value) {
        if(token.IsCancellationRequested) return;
        bool initial=generation==null;
        generation=value;
        if(initial) ui.Run(async()=>{
            if(queryState.memory.Pending is {} opening) await opening.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            Paint(page==null?null:page.Next with {Action=ActivityRead.Open});
        },token);
        else if(page!=null && queryState.memory.Pending?.IsCompleted!=false) Paint();
    }
    private async Task ReadPage(Func<ActivityRequest> build,CancellationToken ct,bool retry=false) {
        more.Enabled=false;
        try {
            var sent=await queryState.memory.Read(build,ct,retry,day=>{
                previous.Text=day.ToShortDateString();
                previous.Tag=Java.Lang.Long.ValueOf(day.Ticks);
                previous.Visibility=ViewStates.Visible;
            },Progress);
            ct.ThrowIfCancellationRequested();
            if(sent?.Action!=ActivityRead.Progress) Paint(sent);
        } finally {if(!token.IsCancellationRequested) more.Enabled=true;}
    }
    private Task<bool> Progress(ActivityRequest move=null) => ActivityReader.FollowProgress(ref sampling,token,()=>{
        int first=list.FirstVisiblePosition;
        return (queryState.memory.Reading.Above.Count==0?page.Next:null,queryState.Pairs,ScreenHost.PageSize,first,
            Math.Max(0,Math.Min(adapter.Count,list.LastVisiblePosition+1)-first),display,queryState.memory.Reading.Before,moreWork);
    },(method,q,ct)=>new ScreenHost(ct).Request(method,q),(work,before,more)=>{
        queryState.memory.Reading.Before=before;
        moreWork=more;
        Paint(move??page.Next,work);
        move=null;
    },()=>{
        ShowStatus(page,page.Next,watches,queryState.Pairs.ToDictionary(p=>p.Definition.Id,p=>p.Definition.Name));
        move=null;
        if(retryRequest==null) more.Visibility=ViewStates.Gone;
    },move);

    private void Followed(ActivityRequest sent)
    {
        if (queryState.memory.Reading.Above.Count != 0 || queryState.memory.Reading.Before!=null) return;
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
        if (watches.ContainsKey(key) || Position(pair, log) is { Closed: true } or { Fault: not null }) return;
        var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct = stop.Token;
        watches.Add(key, stop);
        ui.Run(async () => {
            try {
                if (Position(pair, log) == null) {
                    await ReadPage(() => Position(pair, log) == null && queryState.Pairs.Any(p => p.Definition.Id == pair && p.CurrentLog == log)
                        ? page.Next with { Action = ActivityRead.Newer, Growth = new(pair, log) } : null, ct);
                    ct.ThrowIfCancellationRequested();
                    if (Position(pair, log) is not { Closed: false, Fault: null }) return;
                }
                await ActivityReader.FollowLog(pair, log, generation.Value,
                    async (w, t) => ScreenHost.Value<Wake>(await new ScreenHost(t).Call(ScreenHost.Method(CommandKeys.HostWatch), w)),
                    () => Position(pair, log).Forward, (end, closed) => Through(pair, log, end, closed, ct), _ => Failed(), ct);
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
            if (!ct.IsCancellationRequested) retryRequest ??= page.Next with {Action=ActivityRead.Newer};
        }
    }

    private HistoryPosition Position(string pair, string log) => page.Next.Positions.FirstOrDefault(p => p.Pair == pair && p.Log == log);

    private async Task<bool> Through(string pair, string log, long end, bool closed, CancellationToken ct)
    {
        await ReadPage(() => Position(pair, log) is { Closed: false, Fault: null } source && end > source.Forward
            ? page.Next with { Action = ActivityRead.Newer, Growth = new(pair, log, end) } : null, ct);
        if (closed) await ReadPage(() => {
            if (Position(pair, log) is { Closed: false, Fault: null } source && end == source.Forward) {
                var positions = page.Next.Positions;
                positions[Array.IndexOf(positions, source)] = source with { Closed = true };
            }
            return null;
        }, ct);
        ct.ThrowIfCancellationRequested();
        return !closed && Position(pair, log) is { Closed: false, Fault: null } pos && pos.Forward >= end;
    }

    private void Paint(ActivityRequest sent = null,HistoryRow[] work=null)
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
            if(saved.Above.Count!=0 || sent?.Action==ActivityRead.Open) {
                sampling?.Cancel();
                display=[];
                moreWork=false;
            }
            if(sent!=null || renamed) {
                display=ActivityReader.Display(work??display,page.Rows,ScreenHost.PageSize,moreWork);
                adapter.Update(list,display,sent??page.Next);
            }
            if (saved.Above.Count != 0 || saved.Before!=null || sent?.Action == ActivityRead.Open) {
                foreach (var watch in watches.Values.ToArray()) watch.Cancel();
                watches.Clear();
            }
            Followed(sent);
            if(work==null && saved.Above.Count==0) _=Progress();
        }
        ShowStatus(page==null?null:page with {Rows=display},retryRequest,watches,names);
    }
}
