using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Host.Presentation.ActivityReader;

namespace SyncShark.Host.Presentation;

/// <summary>Shared client side of Activity: scrolling, reply acceptance, retry marks and log following.</summary>
public static class ActivityClient
{
    /// <summary>Whether native demand can move past the current display edge.</summary>
    public static bool CanScroll(ActivityPage page,HistoryRow[] display,bool more,long? before,int above,bool down) => down
        ? more || page.OlderAvailable || display.Count(r=>!r.Line.IsWorking)<page.Rows.Length : above!=0 || before!=null;
    /// <summary>Partition the accepted window or peek at its nearest displaced keys without moving the stack.</summary>
    public static ActivityRequest ScrollRequest(ActivityRequest next, ActivityRead direction, int demand, List<HistoryKey> above, HistoryRow[]? display=null,long? before=null) {
        if(above.Count==0 && display!=null) {
            int drop=display.Take(demand).TakeWhile(r=>r.Line.IsWorking).Count();
            if(direction==ActivityRead.Older && drop>0 || direction==ActivityRead.Newer && before!=null)
                return new(ActivityRead.Progress,next.Query,next.Account,next.Pair,Before:direction==ActivityRead.Older?display[drop-1].Line.Sequence:before,
                    Move:direction==ActivityRead.Older?drop:-demand);
        }
        var keys = next.Anchor!;
        int count = Math.Min(demand,direction == ActivityRead.Older ? keys.Length : above.Count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        if (direction == ActivityRead.Older) return next with { Prefix = keys[..count], Anchor = keys[count..] };
        if (direction != ActivityRead.Newer) throw new ArgumentOutOfRangeException();
        var tail = new HistoryKey[count];
        above.CopyTo(above.Count-count,tail,0,count);
        var sent = next with { Action = direction, Prefix = tail };
        while (!Fit(sent) && count > 1) sent = sent with { Prefix = tail[^(--count)..] };
        return sent;
    }

    /// <summary>The selection opened again when a read answers that its bookmark is gone; null for any other answer.</summary>
    public static ActivityRequest? Reopened(ActivityRequest sent, ApiResult? result) =>
        result?.Status == ApiResult.Faults.Missing && sent.Action != ActivityRead.Open ? Opening(sent) : null;
    private static ActivityRequest Opening(ActivityRequest sent) => new(ActivityRead.Open, sent.Query, sent.Account, sent.Pair, sent.DetailLog, Device: sent.Device);

    /// <summary>False leaves the previous window and stack in place when a seed could not be read.</summary>
    public static bool AcceptScroll(ActivityRequest sent, ActivityRequest accepted, List<HistoryKey> above) {
        // A log that grew does not wait for the rows of a log that is marked already.
        var failed = accepted.Positions!.Where(p => p.FailedRead is { Older: null, End: not null } &&
                (sent.Growth == null || !sent.Positions!.Any(q => q.FailedRead == p.FailedRead)))
            .Select(p => new HistoryKey(p.Pair,p.Log,p.FailedRead!.After,p.FailedRead.End!.Value)).ToHashSet();
        if (sent.Prefix?.Any(failed.Contains) == true || sent.Anchor?.Any(failed.Contains) == true) return false;
        if (sent.Prefix is not {} prefix) return true;
        var visible = accepted.Anchor!.ToHashSet();
        if (sent.Action == ActivityRead.Newer) {
            var first = Array.FindIndex(prefix,visible.Contains);
            int moved = first < 0 ? prefix.Length : prefix.Length - first;
            above.RemoveRange(above.Count-moved,moved);
        } else {
            var ids = sent.Positions!.ToDictionary(p => (p.Pair,p.Log));
            foreach (var key in prefix.Concat(sent.Anchor!).TakeWhile(k => !visible.Contains(k))) {
                var source = ids[(key.Pair,key.Log)];
                above.Add(key with { Pair = source.Pair, Log = source.Log });
            }
        }
        return true;
    }

    /// <summary>What Retry reads: the failed read that still waits, else the marked logs of the window; null when nothing failed.</summary>
    public static ActivityRequest? RetryRequest(ActivityPage? page, ActivityRequest? failed) =>
        failed ?? (page?.Next.Positions!.Any(p => p.Fault != null) == true ? page.Next with { Action = ActivityRead.Retry } : null);

    /// <summary>Takes the page a read brought, or keeps what Retry repeats: a failed growth marks the log that could not be read, a failed Retry
    /// leaves its logs marked, and an opening that failed, or a read that could not list every log, waits until the selection is opened again.</summary>
    public static bool AcceptRead(ActivityRequest sent, ActivityPage? received, string? reason, List<HistoryKey> above, ref ActivityPage? page, ref ActivityRequest? failed) {
        bool opening = failed?.Action == ActivityRead.Open && sent.Action != ActivityRead.Open;
        if (received != null && AcceptScroll(sent,received.Next,above)) {
            page = received;
            if (!opening) failed = reason == null ? null : sent.Action == ActivityRead.Open ? sent : Opening(sent);
            return true;
        }
        if (sent.Growth is {} growth) {
            // The refused page names the log whose shown rows could not be read again; the log that grew then asks once more.
            var kept = page!;
            var unread = received?.Next.Positions!.Where(p => p.Fault != null && Position(kept,p.Pair,p.Log) is { Fault: null }).ToArray() ?? [];
            foreach (var p in unread) page = Placed(page!,Position(kept,p.Pair,p.Log)! with { Fault = p.Fault, FailedRead = p.FailedRead });
            if (unread.Length == 0) MarkFailed(ref page!,ref failed,growth.Pair,growth.Log,growth.End);
        }
        else if (!opening && sent.Action != ActivityRead.Retry) failed = sent;
        return false;
    }

    /// <summary>Keeps a failure with its log: Retry reads from the last accepted record to <paramref name="end"/>, the boundary that could not be read.
    /// A wait that failed knows no boundary, so its range is empty; a log never read is captured from its end.</summary>
    public static void MarkFailed(ref ActivityPage page, ref ActivityRequest? failed, string pair, string log, long? end = null) {
        var place = Position(page,pair,log) ?? new(pair,log,null,0,0,Current:true);
        page = Placed(page,place with { Fault = ApiResult.Faults.Unavailable, FailedRead = place.End == null ? new(pair,log,Older:new())
            : new(pair,log,place.Forward,true,end ?? place.Forward) });
        // A failed move still holds the positions from before this mark.
        if (failed?.Action != ActivityRead.Open) failed = null;
    }

    /// <summary>A log is finished only when the window holds everything up to its proven last record.</summary>
    public static void MarkClosed(ref ActivityPage page, string pair, string log, long end) {
        if (Position(page,pair,log) is { Fault: null } last && last.Forward == end) page = Placed(page,last with { Closed = true });
    }

    /// <summary>One log's place in the accepted window; null while no page holds the log.</summary>
    public static HistoryPosition? Position(ActivityPage page, string pair, string log) => page.Next.Positions!.FirstOrDefault(p => p.Pair == pair && p.Log == log);
    private static ActivityPage Placed(ActivityPage page, HistoryPosition position) => page with { Next = page.Next with { Positions =
        [.. page.Next.Positions!.Where(p => (p.Pair,p.Log) != (position.Pair,position.Log)), position] } };

    /// <summary>Wait for one log alone, from the consumed position; read through each available boundary before watching again.</summary>
    public static async Task FollowLog(string pair,string log,Func<Watch,CancellationToken,Task<Wake>> watch,
        Func<long> position,Func<long,bool,Task<bool>> readThrough,Action<string> fail,CancellationToken ct){
        bool available=true;
        while(!ct.IsCancellationRequested){
            var wake=await watch(new(0,pair,log,available?position():null) {FollowActivity=false},ct);ct.ThrowIfCancellationRequested();
            available=wake.Available;
            if(!available)continue; // a pause, save or restart can leave this log without a writer; keep watching with no position and resume from the read cursor when the writer returns
            if(wake.Position is not {} end){fail(wake.Fault??ApiResult.Faults.Unavailable);return;}
            if(end<position()){fail(ApiResult.Faults.Malformed);return;} // a final boundary behind the consumed cursor is not progress
            if(!await readThrough(end,wake.Closed))return;
        }
    }
}
