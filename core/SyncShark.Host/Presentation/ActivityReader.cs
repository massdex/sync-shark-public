using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>Merge only the next eligible head of each physical log. Within one log the byte cursor, never its clock, advances.</summary>
// One type: the window, its live progress and its scrolling share one selection rule, one row size and one reply budget; the wait between two progress reads is a step of the progress loop.
public sealed class ActivityReader
{
    private sealed class Source(string pair, string log, bool current, HistoryPosition? resume) {
        internal readonly string Pair = pair, Log = log;
        internal bool Current = current, Closed = resume?.Closed ?? false;
        internal long? End = resume?.End, Before = resume?.Before;
        internal long Forward = resume?.Forward ?? 0;
        internal string? Error = resume?.Fault;
        internal RunLines? FailedRead = resume?.FailedRead;
        internal HistoryKey? HeadKey = resume?.Head;
        internal DateTimeOffset? HeadAt = resume?.HeadAt;
        internal HistoryRow? Head;
        internal Queue<LogLineInfo> Raw = new();
        internal readonly Dictionary<string,DateTimeOffset> LiveEnds = resume?.LiveEnded is {} live ? new(live) : [];
        internal readonly Dictionary<string,DateTimeOffset> Ends = resume?.Ended is {} ends ? new(ends) : [];
    }
    private readonly Dictionary<(string,string),Source> sources = [];
    private readonly Dictionary<string,string> names = [];
    private readonly List<HistoryRow> rows = [];
    private readonly ActivityQuery query;
    private readonly int capacity;
    private readonly Func<RunLine,RunHistory?,string,bool> matches;
    private readonly Func<RunLines,CancellationToken,Func<DateTime,Task>?,Task<ApiResult>> read;
    private DateTime? PreviousDay;

    private ActivityReader(ActivityQuery query, int capacity, Func<RunLine,RunHistory?,string,bool> search,
        Func<RunLines,CancellationToken,Func<DateTime,Task>?,Task<ApiResult>> read) {
        this.query = query;
        this.capacity = capacity;
        matches = search;
        this.read = read;
    }

    /// <summary>One selection predicate for physical and executing sources.</summary>
    public static bool Selected(ActivityRequest q,PairDef p) => (q.Pair==null || q.Pair==p.Id) && (string.IsNullOrEmpty(q.Account) || q.Account==p.ConnectionId);
    /// <summary>Compare decoded filters by value, not collection identity.</summary>
    public static bool SameSelection(ActivityRequest? old,ActivityRequest next) => old!=null && old.Account==next.Account && old.Pair==next.Pair && old.DetailLog==next.DetailLog &&
        old.Query.Operations.SetEquals(next.Query.Operations) && old.Query.Types.SetEquals(next.Query.Types) &&
        old.Query with { Operations=next.Query.Operations, Types=next.Query.Types } == next.Query;
    private static bool Current(ActivityQuery q) => q.Show!=ActivityFilter.Runs && q.Span==null && q.Since<=DateTime.Today && q.Until>DateTime.Today;
    /// <summary>Seek in start order without opening any historical source.</summary>
    public static ApiResult ReadProgress(ActivityRequest q,IEnumerable<(PairDef Pair,string Log,PairActivitySlot.WorkingFile[] Files)> live,
        int capacity,string device,string bin,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(q.Action!=ActivityRead.Progress || q.Query==null || !Current(q.Query) || q.Account!=null && string.IsNullOrWhiteSpace(q.Account) || q.Pair!=null && string.IsNullOrWhiteSpace(q.Pair) || q.Before<=0 ||
            q.Take is not >0 || q.Take>capacity || q.First is not >=0 || q.Count is not >=0 || q.Count>q.Take-q.First ||
            q.Move==0 || q.Move>q.Take || q.Move< -q.Take || q.Move!=null && q.Before==null || !ActivityAdmission.ValidQuery(q) || !Fit(q)) return new(ApiResult.Faults.Invalid);
        var search=Matches(q.Query.Search,device,bin);
        var matches=(from source in live from file in source.Files
            let line=RunLine.Working(source.Pair.Id,source.Log,file)
            where Matches(q.Query,line,null,source.Pair.Name,search)
            orderby file.Sequence descending select (file,row:new HistoryRow(line,null,source.Pair.Name))).ToArray();
        int edge=q.Before==null?0:matches.TakeWhile(x=>x.file.Sequence>=q.Before).Count();
        int start=Math.Max(0,edge+Math.Min(0,q.Move??0)), end=start+Math.Min(matches.Length-start,q.Take.Value);
        var next=q with {Move=null,Before=start==0?null:matches[start-1].file.Sequence};
        var rows=new List<HistoryRow>();
        long room=Remaining(ApiResult.Success with {Value=new ActivityPage([],next,false)});
        // On the way back pack the adjacent suffix first, then continue into the old window.
        for(int n=0;n<end-start;n++) {
            ct.ThrowIfCancellationRequested();
            int i=start+n<edge?edge-1-n:start+n;
            var (file,row)=matches[i];
            if(i-start>=q.First && i-start-q.First<q.Count && file.Total!=null) row=row with {Line=row.Line with {BytesDone=file.Done}};
            room-=RowSize(row)+(n==0?0:1);
            if(room<0) {
                if(n==0) return new(ApiResult.Faults.Unrepresentable);
                if(i<edge) {
                    start=i+1;
                    next=next with {Before=matches[i].file.Sequence};
                }
                break;
            }
            rows.Add(row);
        }
        rows.Reverse(0,edge-start);
        var reply=ApiResult.Success with {Value=new ActivityPage([..rows],next,start+rows.Count<matches.Length)};
        return Fit(next) && Remaining(reply)>=0 ? reply : new(ApiResult.Faults.Unrepresentable);
    }
    /// <summary>Fill one window, never mixing history ahead of omitted work.</summary>
    public static HistoryRow[] Display(IEnumerable<HistoryRow> work,IEnumerable<HistoryRow> history,int take,bool more) =>
        [.. work.TakeWhile(r=>r.Line.IsWorking).Concat(more?[]:history).Take(take)];

    /// <summary>One cancellable exchange at a time for the visible selection, including native edge movement.</summary>
    public static Task<bool> FollowProgress(ref CancellationTokenSource? lifetime,CancellationToken owner,
        Func<(ActivityRequest? Selection,IReadOnlyCollection<PairInfo> Pairs,int Take,int First,int Count,HistoryRow[] Display,long? Before,bool More)> input,
        Func<string,ActivityRequest,CancellationToken,Task<ApiResult>> send,Action<HistoryRow[],long?,bool> paint,Action failed,ActivityRequest? move=null) {
        if(move==null && lifetime is {IsCancellationRequested:false} && input() is var current && current.Take>0 && Eligible(current.Selection,current.Pairs)) return Task.FromResult(false);
        lifetime?.Cancel();
        lifetime?.Dispose();
        var source=lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var first=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _=Follow(source,first,input,send,paint,failed,move);
        return first.Task;
    }
    private static bool Eligible(ActivityRequest? q,IReadOnlyCollection<PairInfo> pairs) => q!=null && Current(q.Query) &&
        pairs.Any(p=>Selected(q,p.Definition) && p.Running && p.CurrentLog!=null && p.Activity is {Kind:not (PairActivityKind.Idle or PairActivityKind.WaitForObservations)});
    private static async Task Follow(CancellationTokenSource source,TaskCompletionSource<bool> first,
        Func<(ActivityRequest? Selection,IReadOnlyCollection<PairInfo> Pairs,int Take,int First,int Count,HistoryRow[] Display,long? Before,bool More)> input,
        Func<string,ActivityRequest,CancellationToken,Task<ApiResult>> send,Action<HistoryRow[],long?,bool> paint,Action failed,ActivityRequest? move) {
        var ct=source.Token;
        bool unreadable=false;
        try {
            while(!ct.IsCancellationRequested) {
                var (selection,pairs,take,at,count,display,before,more)=input();
                if(selection==null || take<=0 || !Eligible(selection,pairs)) {
                    if(before!=null || display.FirstOrDefault()?.Line.IsWorking==true) paint([],null,false);
                    break;
                }
                IEnumerable<(string,string?)> Logs(IEnumerable<PairInfo> items)=>items.Where(p=>Selected(selection,p.Definition)).Select(p=>(p.Definition.Id,p.CurrentLog));
                var logs=Logs(pairs).ToHashSet();
                var q=new ActivityRequest(ActivityRead.Progress,selection.Query,selection.Account,selection.Pair,Before:move?.Before??before,
                    Take:take,First:at,Count:count,Move:move?.Move);
                var (page,stale,error)=await FetchProgress(q,send,ct);
                ct.ThrowIfCancellationRequested();
                var now=input();
                bool accepted=false;
                if(!stale && now.Selection==selection && now.Display==display && (now.First,now.Count,now.Take,now.Before)==(at,count,take,before) &&
                    logs.SetEquals(Logs(now.Pairs)) && Eligible(selection,now.Pairs)) {
                    if(error!=null && !unreadable) LogFiles.Report(Method,error);
                    accepted=AcceptProgress(page,q,take,logs,more,before,display,paint,failed,ref unreadable);
                }
                first.TrySetResult(accepted);
                move=null;
                await Task.Delay(ActivityFilter.ProgressPeriod,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        finally {
            first.TrySetResult(false);
            if(!ct.IsCancellationRequested) source.Cancel();
        }
    }

    private static async Task<(ActivityPage? Page,bool Stale,Exception? Error)> FetchProgress(ActivityRequest q,
        Func<string,ActivityRequest,CancellationToken,Task<ApiResult>> send,CancellationToken ct) {
        ActivityPage? page=null;
        bool stale=false;
        Exception? error=null;
        try {
            if(!Fit(q)) throw new InvalidDataException();
            var result=await send(Method,q,ct);
            stale=result.Status==ApiResult.Faults.Stale;
            if(result.IsOk()) page=ApiExchange.Optional<ActivityPage>(result);
        } catch(OperationCanceledException) when(!ct.IsCancellationRequested) { stale=true; }
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.WarningException) { error=e; }
        return (page,stale,error);
    }
    private static bool AcceptProgress(ActivityPage? page,ActivityRequest q,int take,HashSet<(string,string?)> logs,
        bool more,long? before,HistoryRow[] display,Action<HistoryRow[],long?,bool> paint,Action failed,ref bool unreadable) {
        bool accepted=false;
        if(page?.Rows==null || page.Next?.Action!=ActivityRead.Progress || page.Next.Move!=null || page.Next.Before<=0 || page.Next.Query?.Operations==null || page.Next.Query.Types==null || !SameSelection(page.Next,q) ||
            page.Rows.Length>take || page.Rows.Any(r=>r?.Line?.IsWorking!=true || r.Run!=null || r.Line.Pair==null || r.Line.Log==null || r.Line.Sequence<=0 || r.Line.At!=null) ||
            page.Rows.Zip(page.Rows.Skip(1)).Any(x=>x.First.Line.Sequence<=x.Second.Line.Sequence)) {
            if(!unreadable) failed();
            unreadable=true;
        }
        else if(page.Rows.All(r=>logs.Contains((r.Line.Pair!,r.Line.Log)))) {
            accepted=true;
            if(unreadable || more!=page.OlderAvailable || before!=page.Next.Before || !display.TakeWhile(r=>r.Line.IsWorking).SequenceEqual(page.Rows)) paint(page.Rows,page.Next.Before,page.OlderAvailable);
            unreadable=false;
        }
        return accepted;
    }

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
        result?.Status == ApiResult.Faults.Missing && sent.Action != ActivityRead.Open ? new(ActivityRead.Open, sent.Query, sent.Account, sent.Pair, sent.DetailLog) : null;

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
    /// leaves its logs marked, and an opening that failed or could not list every log waits until the selection is opened again.</summary>
    public static bool AcceptRead(ActivityRequest sent, ActivityPage? received, string? reason, List<HistoryKey> above, ref ActivityPage? page, ref ActivityRequest? failed) {
        bool opening = failed?.Action == ActivityRead.Open && sent.Action != ActivityRead.Open;
        if (received != null && AcceptScroll(sent,received.Next,above)) {
            page = received;
            if (!opening) failed = sent.Action == ActivityRead.Open && reason != null ? sent : null;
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

    /// <summary>Read one selected window, reporting only improvements to the preceding local day.</summary>
    // One function: the request is admitted, its logs are gathered and its page is read against the same list of pairs.
    public static async Task<ApiResult> ReadPage(ActivityRequest request, IReadOnlyList<PairInfo> pairs,
        Func<RunList,CancellationToken,IAsyncEnumerable<(string Key,RunInfo Row)>> list,
        Func<RunLines,CancellationToken,Func<DateTime,Task>?,Task<ApiResult>> read,
        int capacity, string device, string bin, Func<object?,Task> progress, CancellationToken ct,
        Func<RunLine,RunHistory?,string,bool>? search=null) {
        ct.ThrowIfCancellationRequested();
        if (request.Query == null || capacity <= 0 || request.Action==ActivityRead.Progress || request.Before!=null || request.Move!=null || request.Take!=null || request.First!=null || request.Count!=null) return new(ApiResult.Faults.Invalid);
        if (request.Account == string.Empty) request = request with { Account = null };
        var reader = new ActivityReader(request.Query,capacity,search ?? Matches(request.Query.Search ?? string.Empty,device,bin),read) { PreviousDay = request.PreviousDay };
        async Task Earlier(DateTime date) {
            if (reader.PreviousDay >= date || date >= request.Query.Since) return;
            ct.ThrowIfCancellationRequested();
            reader.PreviousDay = date;
            await progress(date);
        }
        foreach (var p in pairs) reader.names.Add(p.Definition.Id,p.Definition.Name);
        if (request.Pair != null && reader.names.Count == 0) return new(ApiResult.Faults.Absent);
        if (!ActivityAdmission.Admits(request,capacity,reader.names,pairs)) return new(ApiResult.Faults.Invalid);
        foreach (var pos in request.Positions ?? []) reader.sources.Add((pos.Pair,pos.Log),new(pos.Pair,pos.Log,pos.Current,pos));
        if (request.Growth is {} growth) reader.sources.TryAdd((growth.Pair,growth.Log),new(growth.Pair,growth.Log,true,null));
        string? reason = null;
        if (request.Action == ActivityRead.Open) {
            foreach (var id in reader.names.Keys) {
                if (request.DetailLog is {} log) {
                    reader.sources.Add((id,log),new(id,log,pairs.Any(p => p.Definition.Id == id && p.CurrentLog == log),null));
                    continue;
                }
                try {
                    await foreach (var (_,item) in list(new(id),ct))
                        if (!reader.sources.TryAdd((id,item.Log),new(id,item.Log,item.Current,null))) return new(ApiResult.Faults.Invalid);
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { reason = ApiResult.Faults.Unreadable; }
            }
        }
        var result = await reader.Page(request,reason,Earlier,ct);
        if (request.Action == ActivityRead.Open || result.Status == ApiResult.Faults.Invalid) return result;
        foreach (var s in reader.sources.Values.Where(s => s.Error == ApiResult.Faults.Missing &&
            !pairs.Any(p => p.Definition.Id == s.Pair && p.CurrentLog == s.Log)))
            try { if (!await list(new(s.Pair),ct).AnyAsync(x => x.Row.Log == s.Log,ct)) return new(ApiResult.Faults.Missing); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { break; } // No proof of pruning.
        return result;
    }

    private HistoryRow? Project(Source s, LogLineInfo item, bool? backwards) {
        var evt = item.Event;
        var line = new RunLine(item.RecordEnd!.Value,s.Pair,s.Log,item.At,evt) { RecordStart = item.RecordStart, RecordEnd = item.RecordEnd };
        var run = RunHistory.Read(evt);
        if (query.Span is {} span) {
            if (run != null && run.Kind == span.Kind && run.Start == span.Start) {
                if (run.Outcome == RunHistory.Running) {
                    if (backwards == true) { s.Raw.Clear(); s.Before = 0; }
                } else {
                    if (backwards == true) rows.Clear();
                    s.Closed = true;
                }
            }
            return evt.Kind == RunEventKind.Stage || backwards == false && s.Closed ? null : new(line,null,names[s.Pair]);
        }
        if (run is { Outcome: RunHistory.Running }) {
            if (s.Ends.TryGetValue(run.Kind,out var ended) && ended == run.Start ||
                s.LiveEnds.TryGetValue(run.Kind,out var live) && live == run.Start) {
                if (backwards == true) {
                    if (ended == run.Start) s.Ends.Remove(run.Kind);
                    if (s.LiveEnds.GetValueOrDefault(run.Kind) == run.Start) s.LiveEnds.Remove(run.Kind);
                }
                return null;
            }
            if (!item.Open && s.Current) return null;
            run = ActivityMatch.Settled(run,item.Open);
        } else if (run != null && backwards != null) {
            if (backwards.Value) s.Ends[run.Kind] = run.Start;
            else {
                s.LiveEnds.TryAdd(run.Kind,run.Start);
                rows.RemoveAll(r => r.Line.Pair == s.Pair && r.Line.Log == s.Log && r.Run is { Outcome: RunHistory.Running } prior &&
                    ActivityMatch.Ends(run,prior));
            }
        }
        if(!ActivityMatch.Shown(query.Show,evt.Kind,run!=null,RunEventText.IsExplorerStatusFailure(evt)))return null;
        var name=names[s.Pair];
        return ActivityFilter.InPeriod(line,run,query.Since,query.Until) && Matches(query,line,run,name,matches)?new(line,run,name):null;
    }
    private static bool Matches(ActivityQuery q,RunLine line,RunHistory? run,string name,Func<RunLine,RunHistory?,string,bool> search) =>
        q.Path?.Matches(line.Event.Path)!=false && (q.Category==null || RunHistory.Category(line.Event)==q.Category) &&
        ActivityMatch.Matches(line.Event,q.Operations,q.Types) && search(line,run,name);

    /// <summary>Prepare one selection without changing the spelling displayed or returned in its bookmark.</summary>
    public static Func<RunLine,RunHistory?,string,bool> Matches(string search,string device,string bin) => Matches(search,device,bin,out _,out _);

    internal static Func<RunLine,RunHistory?,string,bool> Matches(string search,string device,string bin,
        out Func<string,bool> field,out Func<string,bool> label) {
        if (search.Length == 0) { field=label=static _=>true; return static (_,_,_) => true; }
        var term = PathNames.Composed(search);
        bool Has(string text) => PathNames.Composed(text).Contains(term,StringComparison.OrdinalIgnoreCase);
        // Only selected pair names and event kinds repeat across the selection, never retain row text.
        var labels = new Dictionary<string,bool>();
        bool Label(string text) => labels.TryGetValue(text,out var found) ? found : labels[text] = Has(text);
        field=Has; label=Label;
        return (line,run,pair) => Label(pair) || Label(line.Event.Kind.ToString()) || (run==null
            ? Has(line.Text) || Has(RunLineText.Subtitle(line,null,device,bin)) || !line.IsPerFile && Has(RunLineText.Title(line,null))
            : Has(run.Kind) || Has(run.Outcome) || Has(RunLineText.Title(line,run)+" "+RunLineText.Subtitle(line,run,device,bin)+" "+RunLineText.Detail(line,run)));
    }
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

    private async Task<HistoryRow?> RestoreWindow(Source s, HistoryKey key, Func<DateTime,Task> previous, CancellationToken ct) {
        var input = new RunLines(s.Pair,s.Log,key.RecordStart,true,key.RecordEnd);
        var result = await read(input,ct,previous);
        ct.ThrowIfCancellationRequested();
        if (!result.IsOk() || ApiExchange.Optional<LinePage>(result) is not { Items: [var item] } ||
            item.RecordStart != key.RecordStart || item.RecordEnd != key.RecordEnd || s.HeadKey == key && s.HeadAt != item.At) {
            s.Error ??= result.IsOk() ? ApiResult.Faults.Invalid : result.Status;
            s.FailedRead ??= input;
            return null;
        }
        return Project(s,item,null);
    }

    // A retired start is a candidate only after its matching terminal has been ruled out at the same cursor.
    private async Task Prime(Source s, Func<DateTime,Task> previous, CancellationToken ct) {
        while (s.HeadKey == null) {
            ct.ThrowIfCancellationRequested();
            if (s.Raw.TryDequeue(out var item)) {
                if (Project(s,item,true) is not {} row) continue;
                // A rewind may have placed an earlier terminal above this cursor. Verify a retired, apparently unmatched Start.
                if (row.Run is { Outcome: RunHistory.Unexpected } retired && !await Unmatched(item.RecordEnd!.Value,retired)) {
                    if (s.Error == null) continue;
                    s.Before = item.RecordEnd;
                    return;
                }
                s.Head = row;
                s.HeadKey = new(s.Pair,s.Log,item.RecordStart!.Value,item.RecordEnd!.Value);
                s.HeadAt = item.At;
                return;
            }
            if (s.Error != null || s.Before == 0) return;
            var input = new RunLines(s.Pair,s.Log,ShowFiles:query.Span != null || query.Show != ActivityFilter.Runs,End:s.End == null ? query.SpanEnd : s.Forward,
                Since:query.Span == null ? query.Since.ToUniversalTime() : null,
                Until:query.Span == null ? query.Until.ToUniversalTime() : null,Scope:query.Path,Older:new(s.Before));
            var result = await read(input,ct,previous);
            ct.ThrowIfCancellationRequested();
            if (!result.IsOk()) { s.Error = result.Status; s.FailedRead = input; }
            if (ApiExchange.Optional<LinePage>(result) is not { Older: {} cursor, End: {} end } page || cursor.Before >= s.Before) {
                s.Error ??= ApiResult.Faults.Malformed;
                s.FailedRead ??= input;
                return;
            }
            if (s.End == null && query.SpanEnd is {} fixedEnd && result.IsOk() &&
                (page.Items.Count == 0 || page.Items[0].RecordEnd != fixedEnd || RunHistory.Read(page.Items[0].Event) is not {} terminal ||
                    terminal.Kind != query.Span!.Kind || terminal.Start != query.Span.Start || terminal.Outcome == RunHistory.Running)) {
                s.Error = ApiResult.Faults.Invalid;
                return;
            }
            if (s.End == null) s.Forward = end;
            s.End ??= end;
            s.Raw = new(page.Items);
            s.Before = cursor.Before ?? 0;
        }

        async Task<bool> Unmatched(long after, RunHistory retired) {
            while (after < s.Forward) {
                var input = new RunLines(s.Pair,s.Log,after,End:s.Forward);
                var result = await read(input,ct,previous);
                ct.ThrowIfCancellationRequested();
                if (!result.IsOk() || ApiExchange.Optional<LinePage>(result) is not {} page || page.Position <= after) {
                    s.Error ??= result.IsOk() ? ApiResult.Faults.Malformed : result.Status;
                    s.FailedRead ??= input;
                    return false;
                }
                foreach (var entry in page.Items)
                    if (RunHistory.Read(entry.Event) is {} marker && marker.Kind == retired.Kind)
                        return !ActivityMatch.Ends(marker,retired);
                after = page.Position;
            }
            return true;
        }
    }

    private Source? Heads(Dictionary<Source,Queue<HistoryRow>> visible) {
        DateTimeOffset? Label(Source s) => visible.TryGetValue(s,out var group) && group.TryPeek(out var row) ? row.Line.At : s.HeadAt;
        return sources.Values.Where(s => Label(s) != null).OrderByDescending(Label)
            .ThenBy(s => s.Pair,StringComparer.Ordinal).ThenBy(s => s.Log,StringComparer.Ordinal).FirstOrDefault();
    }

    // The forward cursor and the outstanding starts must advance together until the captured end is reached.
    private async Task ReadThrough(Source s, long end, Func<DateTime,Task> previous, CancellationToken ct) {
        var newest = new LinkedList<HistoryRow>();
        var starts = new Dictionary<string,LinkedListNode<HistoryRow>>();
        bool settlement = false;
        while (s.Forward < end && !s.Closed) {
            var input = new RunLines(s.Pair,s.Log,s.Forward,true,end);
            var result = await read(input,ct,previous);
            ct.ThrowIfCancellationRequested();
            if (!result.IsOk()) { s.Error ??= result.Status; s.FailedRead ??= input; }
            if (ApiExchange.Optional<LinePage>(result) is not {} page || page.Position <= s.Forward) {
                s.Error ??= ApiResult.Faults.Malformed;
                s.FailedRead ??= input;
                break;
            }
            foreach (var item in page.Items) {
                if (query.Span == null && item.At.LocalDateTime < query.Since && query.Path?.Matches(item.Event.Path) != false)
                    await previous(item.At.LocalDateTime.Date);
                if (RunHistory.Read(item.Event) is { Outcome: not RunHistory.Running } terminal) {
                    settlement = true;
                    if (starts.TryGetValue(terminal.Kind,out var node) && ActivityMatch.Ends(terminal,node.Value.Run!)) {
                        newest.Remove(node);
                        starts.Remove(terminal.Kind);
                    }
                }
                if (Project(s,item,false) is not {} row) continue;
                var added = newest.AddLast(row);
                if (row.Run is { Outcome: RunHistory.Running } start) starts[start.Kind] = added;
                // An unsettled Start cannot displace a settled candidate. The writer has one open run per kind.
                if (newest.Count > capacity + 1 + starts.Count) {
                    if (newest.First!.Value.Run is { Outcome: RunHistory.Running } dropped) starts.Remove(dropped.Kind);
                    newest.RemoveFirst();
                }
            }
            s.Forward = page.Position;
            if (!result.IsOk()) break;
        }
        rows.AddRange(newest);
        if (settlement && s.HeadKey is {} key && s.Error == null) {
            s.Head = await RestoreWindow(s,key,previous,ct);
            if (s.Head == null && s.Error == null) {
                s.Before = key.RecordStart;
                s.HeadKey = null;
                s.HeadAt = null;
            }
        }
    }

    private Dictionary<Source,Queue<HistoryRow>> MergeVisible() {
        var groups = rows.GroupBy(r => sources[(r.Line.Pair!,r.Line.Log!)])
            .ToDictionary(g => g.Key,g => new Queue<HistoryRow>(g.OrderByDescending(r => r.Line.RecordEnd)));
        rows.Clear();
        return groups;
    }

    private static int RowSize(HistoryRow row) => JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length;
    private static long Remaining(ApiResult result) => PipeFrame.MaximumPayload-(ApiWire.Frame(PipeFrame.Result,result).Length-sizeof(byte));
    private ApiResult Capture(ActivityRequest request, string? reason, int top, int incoming) {
        if (sources.Values.Any(s => s.Error == ApiResult.Faults.Invalid)) return new(ApiResult.Faults.Invalid);
        var keys = rows.Select(r => new HistoryKey(r.Line.Pair!,r.Line.Log!,r.Line.RecordStart!.Value,r.Line.RecordEnd!.Value)).ToArray();
        int first = 0, end = keys.Length;
        var sizes = rows.Select((row,i) => RowSize(row) +
            JsonSerializer.SerializeToUtf8Bytes(keys[i],ApiWire.Json).Length).ToArray();
        long bytes = sizes.Sum(size => (long)size);
        while (true) {
            var positions = sources.Values.Select(s => new HistoryPosition(s.Pair,s.Log,s.End,s.HeadKey?.RecordEnd ?? s.Before ?? 0,s.Forward,
                s.Ends.Count == 0 ? null : s.Ends,s.LiveEnds.Count == 0 ? null : s.LiveEnds,s.HeadKey,s.HeadAt,s.Current,s.Closed,s.Error,s.FailedRead)).ToArray();
            var next = request with { Action = ActivityRead.Older, Positions = positions, PreviousDay = PreviousDay, Anchor = [], Prefix = null, Growth = null };
            var page = new ActivityPage([],next,positions.Any(p => p.Head != null && p.Fault == null));
            var result = reason != null || positions.Any(p => p.Fault != null)
                ? new ApiResult(ApiResult.Faults.Partial,page,reason) : ApiResult.Success with { Value = page };
            int count = end-first;
            // Both arrays already include their brackets. Each non-first element adds one comma to each.
            if (count <= capacity && bytes + Math.Max(0,count-1) * 2 <= Remaining(result)) {
                next = next with { Anchor = keys[first..end] };
                if (Fit(next)) {
                    var reply = result with { Value = page with { Rows = rows.GetRange(first,count).ToArray(), Next = next } };
                    if (Remaining(reply)>=0) return reply;
                }
            }
            if (count == 0) return new(ApiResult.Faults.Unrepresentable);
            if (count > 1 && (first < top || incoming > 0 && end <= incoming)) {
                bytes -= sizes[first++];
                continue;
            }
            var key = keys[--end];
            bytes -= sizes[end];
            var s = sources[(key.Pair,key.Log)];
            if (count == 1) {
                s.Error ??= ApiResult.Faults.Unrepresentable;
                s.FailedRead ??= new(s.Pair,s.Log,key.RecordStart,true,key.RecordEnd);
            }
            s.HeadKey = key;
            s.HeadAt = rows[end].Line.At;
        }
    }

    private static readonly string Method;
    static ActivityReader() {
        using var catalog = EmbeddedJson.Load(typeof(ResourceNames).Assembly,ResourceNames.Cli);
        Method = CliCatalogResource.Methods(catalog.RootElement)[nameof(ActivityRequest)];
    }
    private static bool Fit(ActivityRequest request) {
        // One upward locator has a longer envelope than Growth, Retry or an Older partition.
        if (request.Action == ActivityRead.Older && request.Positions is { Length: > 0 } positions) {
            var source = positions.MaxBy(p => p.Forward)!;
            request = request with { Action = ActivityRead.Newer, Prefix = [new(source.Pair,source.Log,source.Forward,source.Forward)] };
        }
        return ApiWire.CallFrame(Method,request,new string('0',ResourceNames.IdLength)).Length - sizeof(byte) <= PipeFrame.MaximumPayload;
    }

    private async Task<bool> Seed(IEnumerable<HistoryKey> keys,bool prepend,Func<DateTime,Task> previous,CancellationToken ct) {
        foreach (var key in keys) {
            var s = sources[(key.Pair,key.Log)];
            var error = s.Error;
            if (await RestoreWindow(s,key,previous,ct) is {} row) rows.Insert(prepend ? 0 : rows.Count,row);
            else if (s.Error != error) return false;
        }
        return true;
    }

    private async Task Retry(Func<DateTime,Task> previous,CancellationToken ct) {
        foreach (var s in sources.Values.Where(s => s.Error != null)) {
            var failed = s.FailedRead!;
            s.Error = null;
            s.FailedRead = null;
            // A failed terminal proof resumes backward at its Start, not as one record spanning the proof range.
            if (failed.Older is {} older) {
                s.Before = older.Before;
                s.HeadKey = null;
                s.HeadAt = null;
            } else if (failed.End > s.Forward) await ReadThrough(s,failed.End.Value,previous,ct);
            // An empty range is a wait that failed: it lost no line, and following goes on from the same cursor.
            else if (failed.End > failed.After && (s.HeadKey != null || s.Before == 0 || failed.After < s.Before) && failed.End is {} through && s.HeadKey?.RecordEnd != through &&
                !rows.Exists(r => (r.Line.Pair,r.Line.Log,r.Line.RecordEnd) == (s.Pair,s.Log,through)) && // The row may have been read again since.
                await RestoreWindow(s,new(s.Pair,s.Log,failed.After,through),previous,ct) is {} recovered) rows.Add(recovered);
        }
    }

    // The next cursor depends on which heads this merge displaced, including a short final window.
    private async Task<ApiResult> Page(ActivityRequest request, string? reason, Func<DateTime,Task> previous, CancellationToken ct) {
        var prefix = request.Prefix ?? [];
        var anchor = request.Anchor ?? [];
        bool down = request.Action == ActivityRead.Older;
        bool overlap = down && prefix.Length != 0 && anchor.Length != 0;
        if (!down && !await Seed(prefix.Reverse(),true,previous,ct)) return Capture(request,reason,0,0);
        int incoming = rows.Count;
        if ((!down || overlap) && !await Seed(anchor,false,previous,ct)) return Capture(request,reason,0,0);
        if (request.Action == ActivityRead.Newer && request.Growth == null) return Capture(request,reason,0,incoming);
        int top = overlap ? rows.Count : 0;
        if (request.Growth is { End: {} end } growth) await ReadThrough(sources[(growth.Pair,growth.Log)],end,previous,ct);
        if (request.Action == ActivityRead.Retry) await Retry(previous,ct);
        var visible = request.Growth != null || request.Action == ActivityRead.Retry ? MergeVisible() : [];
        var accepted = visible.Values.SelectMany(q => q).Select(r => (r.Line.Pair,r.Line.Log,r.Line.RecordEnd)).ToHashSet();
        foreach (var s in sources.Values) await Prime(s,previous,ct);
        int target = overlap ? top + prefix.Length : capacity;
        // A running drill-down may already have ended. Rows beyond its terminal are provisional until we meet its own marker.
        bool pendingDetail = request.Action == ActivityRead.Open && query.Span != null && query.SpanEnd == null;
        (HistoryKey Key,DateTimeOffset? At)? displaced = null;
        while (Heads(visible) is {} winner && (rows.Count < target || pendingDetail && !winner.Closed)) {
            ct.ThrowIfCancellationRequested();
            if (visible.TryGetValue(winner,out var group) && group.TryDequeue(out var existing)) {
                rows.Add(existing);
                continue;
            }
            var key = winner.HeadKey!.Value;
            var row = winner.Head ?? await RestoreWindow(winner,key,previous,ct);
            winner.Head = null;
            winner.HeadKey = null;
            winner.HeadAt = null;
            if (winner.Error != null && row == null) continue;
            if (winner.Raw.Count == 0 && winner.Before == key.RecordEnd) winner.Before = key.RecordStart;
            if (row != null && !accepted.Contains((key.Pair,key.Log,key.RecordEnd))) {
                if (rows.Count < target) rows.Add(row);
                else displaced ??= (key,row.Line.At);
            }
            await Prime(winner,previous,ct);
        }
        if (displaced is {} next) {
            var detail = sources[(next.Key.Pair,next.Key.Log)];
            if (!detail.Closed) { detail.HeadKey = next.Key; detail.HeadAt = next.At; }
        }
        foreach (var (s,group) in visible) {
            if (!group.TryPeek(out var row)) continue;
            s.HeadKey = new(s.Pair,s.Log,row.Line.RecordStart!.Value,row.Line.RecordEnd!.Value);
            s.HeadAt = row.Line.At;
        }
        if (overlap && rows.Count < capacity) {
            int before = rows.Count;
            await Seed(prefix.Reverse().Take(capacity-before),true,previous,ct);
            top += rows.Count-before;
        }
        ct.ThrowIfCancellationRequested();
        return Capture(request,reason,top,0);
    }
}
