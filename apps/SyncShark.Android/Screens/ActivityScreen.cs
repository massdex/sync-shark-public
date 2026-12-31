using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Maintains the visible Activity window, its reading position and live log subscriptions.</summary>
internal sealed class ActivityScreen(Main ui, HistoryPage queryState, CancellationToken token) : ActivityView
{
    private CancellationTokenSource? sampling;
    private HistoryRow[] display=[];
    private bool moreWork, reading;
    private readonly Dictionary<(string Pair, string Log), CancellationTokenSource> watches = [];
    private bool shown;
    private ActivityPage? page=>queryState.memory.Reading.Page;
    private ActivityRequest? retryRequest=>ActivityClient.RetryRequest(page,queryState.memory.Reading.Retry);

    internal void Saved()
    {
        if (token.IsCancellationRequested || page == null || list.IsLayoutRequested || list.GetChildAt(0) is not {} row) return;
        if (list.FirstVisiblePosition >= adapter.Count) return;
        queryState.memory.Reading.First = adapter[list.FirstVisiblePosition].Line.DisplayKey;
        queryState.memory.Reading.Top = row.Top;
    }

    internal void BuildView()
    {
        Build(ui, queryState);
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
            var motion = e.Event!;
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
        list.GenericMotion += (_, e) => e.Handled = e.Event is { ActionMasked: MotionEventActions.Scroll } motion && Move(-motion.GetAxisValue(Axis.Vscroll));
        list.KeyPress += (_, e) => e.Handled = e.Event is { Action: KeyEventActions.Down } && Move(e.KeyCode switch {
            Keycode.DpadDown or Keycode.PageDown or Keycode.MoveEnd => 1,
            Keycode.DpadUp or Keycode.PageUp or Keycode.MoveHome => -1,
            _ => 0
        });

        bool Move(float delta)
        {
            if (delta == 0 || busy || token.IsCancellationRequested || page == null || adapter.Count == 0 ||
                list.IsLayoutRequested || list.CanScrollVertically(Math.Sign(delta))) return false;
            bool down = delta > 0;
            var saved=queryState.memory.Reading;
            if (list.GetChildAt(0) is not {Height: > 0} row || !ActivityClient.CanScroll(page,display,moreWork,saved.Before,saved.Above.Count,down)) return false;
            int offscreen = down ? list.FirstVisiblePosition : adapter.Count - list.LastVisiblePosition - 1;
            int stride = row.Height;
            int leaving = offscreen > 0 ? offscreen : Math.Min(AllButOne(adapter.Count), (int)Math.Ceiling(Math.Abs(delta) / stride));
            // A joined row leaves with all its waits, but one read row stays to join the next window.
            int demand = Math.Min(adapter.Reads(leaving, down), AllButOne(display.Length));
            // Nothing here tells of new logs of another device, so the way back to its newest rows opens the page anew.
            bool newest = !down && ui.Away != null && demand >= saved.Above.Count;
            moving = false;
            busy = true;
            ui.Run(async () => {
                try {
                    sampling?.Cancel();
                    await ReadPage(()=>{
                        // A read that ended while this one waited can have opened the page anew.
                        var place=queryState.memory.Reading;
                        return !ActivityClient.CanScroll(page,display,moreWork,place.Before,place.Above.Count,down) ? null
                            : newest ? queryState.Selection : ActivityClient.ScrollRequest(page.Next,down?ActivityRead.Older:ActivityRead.Newer,demand,place.Above,display,place.Before);
                    },token,newest);
                } finally { busy = false; }
            }, token);
            return true;
        }
    }

    // A list of one row moves by that row.
    private static int AllButOne(int rows) => rows > 1 ? rows - 1 : rows;

    internal void HostChanged() {
        if(token.IsCancellationRequested) return;
        bool initial=!shown;
        shown=true;
        if(initial) ui.Run(async()=>{
            if(queryState.memory.Pending is {} opening) await opening.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            Paint(page==null?null:page.Next with {Action=ActivityRead.Open});
        },token);
        else if(queryState.memory.Pending?.IsCompleted!=false) Paint();
    }
    /// <summary>Reads the newest rows again when something of another device arrived; older rows on screen stay until the way back up.</summary>
    internal Task Arrived()
    {
        var read=ReadPage(()=>queryState.memory.Reading.Above is {Count:>0}?null:queryState.Selection,token,true);
        ShowStatus();
        return read;
    }
    // A page that is opened anew in place is painted like one that grew: the row on top keeps its place.
    private async Task ReadPage(Func<ActivityRequest?> build,CancellationToken ct,bool inPlace=false) {
        reading=true;
        bool failed=false;
        try {
            var sent=await queryState.memory.Read(()=>{failed=retryRequest!=null; return build();},ct,Progress);
            ct.ThrowIfCancellationRequested();
            reading=false;
            if(sent?.Action==ActivityRead.Progress) return;
            if(failed && retryRequest==null) sampling?.Cancel(); // Retry hid whether the working files can be read, so the paint asks for them anew once nothing has failed any more.
            Paint(inPlace && sent!=null?sent with {Action=ActivityRead.Newer}:sent);
        } finally {reading=false;}
    }
    internal void Retry() {
        if(!reading && !token.IsCancellationRequested) ui.Run(()=>ReadPage(()=>retryRequest,token),token);
    }
    private Task<bool> Progress(ActivityRequest? move=null) => ActivityProgress.FollowProgress(ref sampling,token,()=>{
        int first=list.FirstVisiblePosition;
        return (page is {} read && queryState.memory.Reading.Above.Count==0?read.Next:null,queryState.Pairs,ScreenHost.PageSize,first,
            first<adapter.Count ? Math.Min(adapter.Count-first,list.ChildCount) : 0,
            WorkUnread ? null : display,queryState.memory.Reading.Before,moreWork);
    },(method,q,ct)=>new ScreenHost(ct).Request(method,q),(work,before,more)=>{
        queryState.memory.Reading.Before=before;
        moreWork=more;
        Paint(move??page?.Next,work);
        move=null;
    },()=>{
        ShowStatus(true);
        move=null;
    },move);

    private void Followed(ActivityPage page)
    {
        if (ui.Away != null) return; // Its logs are not written here: a pair of this phone can have the same ID.
        if (queryState.memory.Reading.Above.Count != 0 || queryState.memory.Reading.Before!=null) return;
        if (page.Next.Query.Span is {} span) {
            if (span.Outcome == RunHistory.Running && page.Next is { Pair: {} pair, DetailLog: {} log }) Watch(pair, log);
            return;
        }
        if (queryState.LastDay != null) return;
        // A rotated writer still owes its last flush until the host proves it closed.
        foreach (var pos in (page.Next.Positions ?? []).Where(p => p.Current && !p.Closed)) Watch(pos.Pair, pos.Log);
        foreach (var p in queryState.Pairs)
            if (p.CurrentLog != null && (page.Next.Pair == null || page.Next.Pair == p.Definition.Id))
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
            bool failed = false;
            try {
                if (Position(pair, log) == null) {
                    await ReadPage(() => Position(pair, log) == null && queryState.Pairs.Any(p => p.Definition.Id == pair && p.CurrentLog == log) && page is {} read
                        ? read.Next with { Action = ActivityRead.Newer, Growth = new(pair, log) } : null, ct);
                    ct.ThrowIfCancellationRequested();
                    if (Position(pair, log) is not { Closed: false, Fault: null }) return;
                }
                try {
                    await ActivityClient.FollowLog(pair, log,
                        async (w, t) => ScreenHost.Value<Wake>(await new ScreenHost(t).Call(ScreenHost.Method(CommandKeys.HostWatch), w)),
                        () => Position(pair, log)?.Forward ?? 0, (end, closed) => Through(pair, log, end, closed, ct), _ => failed = true, ct);
                } catch (Exception ex) when (InlineFolderLoad.Expected(ex)) {
                    ct.ThrowIfCancellationRequested();
                    LogFiles.Report(nameof(ActivityClient.FollowLog), ex);
                    failed = true;
                }
                // Between two pages: a page asked for before the failure would take the mark away.
                if (failed) await ReadPage(() => {
                    if (page is {} read) {
                        ActivityClient.MarkFailed(ref read, ref queryState.memory.Reading.Retry, pair, log);
                        queryState.memory.Reading.Page = read;
                    }
                    return null;
                }, ct);
            } finally {
                if (watches.GetValueOrDefault(key) == stop) watches.Remove(key);
                stop.Dispose();
                if (!ct.IsCancellationRequested) Paint();
            }
        }, ct);
    }

    private HistoryPosition? Position(string pair, string log) => page is {} read ? ActivityClient.Position(read, pair, log) : null;

    private async Task<bool> Through(string pair, string log, long end, bool closed, CancellationToken ct)
    {
        await ReadPage(() => Position(pair, log) is { Closed: false, Fault: null } source && end > source.Forward && page is {} read
            ? read.Next with { Action = ActivityRead.Newer, Growth = new(pair, log, end) } : null, ct);
        if (closed) await ReadPage(() => {
            if (page is {} read) {
                ActivityClient.MarkClosed(ref read, pair, log, end);
                queryState.memory.Reading.Page = read;
            }
            return null;
        }, ct);
        ct.ThrowIfCancellationRequested();
        return !closed && Position(pair, log) is { Closed: false, Fault: null } pos && pos.Forward >= end;
    }

    private void Paint(ActivityRequest? sent = null,HistoryRow[]? work=null)
    {
        token.ThrowIfCancellationRequested();
        var names = queryState.Pairs.ToDictionary(p => p.Definition.Id, p => p.Definition.Name);
        // An opened or moved window is built without live progress.
        bool still=page!=null && (queryState.memory.Reading.Above.Count!=0 || sent?.Action==ActivityRead.Open);
        if (page != null) {
            bool renamed = false;
            for (int i = 0; i < page.Rows.Length; i++) {
                var row = page.Rows[i];
                if (row.Line.Pair is {} pair && names.TryGetValue(pair, out var name) && name != row.PairName) {
                    page.Rows[i] = row with { PairName = name };
                    renamed = true;
                }
            }
            ref var saved = ref queryState.memory.Reading;
            if(still) {
                sampling?.Cancel();
                moreWork=false;
            }
            if(sent!=null || renamed) {
                display=ActivityReader.Display(work??(still?[]:display),page.Rows,ScreenHost.PageSize,moreWork);
                adapter.Update(list,display,sent??page.Next);
            }
            if (still || saved.Before!=null) {
                foreach (var watch in watches.Values.ToArray()) watch.Cancel();
                watches.Clear();
            }
            Followed(page);
        }
        ShowStatus(work==null && !still && WorkUnread); // The warning of the working files stands until they are read or need not be.
        if(work==null && page!=null && queryState.memory.Reading.Above.Count==0) _=Progress();
    }
    // While what arrived is read, another device's empty list proves nothing yet.
    private void ShowStatus(bool unread=false)=>ShowStatus(page==null || reading && display.Length==0 && ui.Away!=null?null:page with {Rows=display},unread || retryRequest!=null,retryRequest==null?null:Retry);
}
