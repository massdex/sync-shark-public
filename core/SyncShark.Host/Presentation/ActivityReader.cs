using K = SyncShark.Core.Contracts.PairActivityKind;
using System.Text.Json;
using SyncShark.Core.Contracts;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host.Presentation;

/// <summary>Merge only the next eligible head of each physical log. Within one log the byte cursor, never its clock, advances.</summary>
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
    private readonly string device, bin;
    private readonly Func<RunLines,CancellationToken,Func<DateTime,Task>?,Task<ApiResult>> read;
    private DateTime? PreviousDay;

    private ActivityReader(ActivityQuery query, int capacity, string device, string bin,
        Func<RunLines,CancellationToken,Func<DateTime,Task>?,Task<ApiResult>> read) {
        this.query = query;
        this.capacity = capacity;
        this.device = device;
        this.bin = bin;
        this.read = read;
    }

    /// <summary>Partition the accepted window or peek at its nearest displaced keys without moving the stack.</summary>
    public static ActivityRequest ScrollRequest(ActivityRequest next, ActivityRead direction, int demand, List<HistoryKey> above) {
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

    /// <summary>False leaves the previous window and stack in place when a seed could not be read.</summary>
    public static bool AcceptScroll(ActivityRequest sent, ActivityRequest accepted, List<HistoryKey> above) {
        var failed = accepted.Positions!.Where(p => p.FailedRead is { Older: null, End: not null })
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

    /// <summary>Read one selected window, reporting only improvements to the preceding local day.</summary>
    public static async Task<ApiResult> ReadPage(ActivityRequest request, IReadOnlyList<PairInfo> pairs,
        Func<RunList,CancellationToken,IAsyncEnumerable<(string Key,RunInfo Row)>> list,
        Func<RunLines,CancellationToken,Func<DateTime,Task>?,Task<ApiResult>> read,
        int capacity, string device, string bin, Func<object?,Task> progress, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if (request.Query == null || capacity <= 0) return new(ApiResult.Faults.Invalid);
        if (request.Account == string.Empty) request = request with { Account = null };
        var reader = new ActivityReader(request.Query,capacity,device,bin,read) { PreviousDay = request.PreviousDay };
        async Task Earlier(DateTime date) {
            if (reader.PreviousDay >= date || date >= request.Query.Since) return;
            ct.ThrowIfCancellationRequested();
            reader.PreviousDay = date;
            await progress(date);
        }
        foreach (var p in pairs) reader.names.Add(p.Definition.Id,p.Definition.Name);
        if (request.Pair != null && reader.names.Count == 0) return new(ApiResult.Faults.Absent);
        if (!reader.Select(request,pairs)) return new(ApiResult.Faults.Invalid);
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

    private static bool Kind(string kind) => kind is RunHistory.AutoSync or RunHistory.Repair;
    /// <summary>Read only live membership; sample byte counters after filtering and slicing.</summary>
    public static ApiResult ReadProgress(ActivityRequest request,IEnumerable<(PairDef Pair,string Log,PairActivitySlot.WorkingFile[] Files)> members,int capacity,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if (request.Action != ActivityRead.Progress || request.Query is not {} q || !ValidQuery(request) || request.Pair == string.Empty ||
            request.DetailLog != null || request.Positions != null || request.Anchor != null || request.Prefix != null || request.Growth != null || request.PreviousDay != null ||
            request.Before <= 0 || request.Take is not int take || take <= 0 || take > capacity || request.First is not int first || first < 0 ||
            request.Count is not int count || count < 0 || count > take-first) return new(ApiResult.Faults.Invalid);
        var matches = new List<(HistoryRow Row,PairActivitySlot.WorkingFile File)>();
        if (Eligible(q)) foreach (var (pair,log,files) in members) {
            if (!Selected(request,pair)) continue;
            foreach (var file in files) {
                ct.ThrowIfCancellationRequested();
                if (file.Ordinal >= request.Before) continue;
                var line = RunLine.Working(pair.Id,log,file);
                if (Filter(q,line,null,pair.Name,DeviceWords.Device,DeviceWords.Bin) is {} row) matches.Add((row,file));
            }
        }
        matches.Sort((x,y) => y.File.Ordinal.CompareTo(x.File.Ordinal));
        var slice = matches.Take(take).Select((m,i) => i >= first && i < first+count && m.File.Total is > 0
            ? m.Row with { Line = m.Row.Line with { BytesDone = m.File.Done, Event = m.Row.Line.Event with { Size = m.File.Total } } } : m.Row).ToArray();
        var page = new ActivityPage([],request,false);
        var allowance = Remaining(ApiResult.Success with { Value = page });
        long used = 0;
        int length = Array.FindIndex(slice,row => (used += RowBytes(row) + 1) > allowance + 1);
        if (length < 0) length = slice.Length;
        if (length == 0 && (matches.Count != 0 || allowance < 0)) return new(ApiResult.Faults.Unrepresentable);
        return ApiResult.Success with { Value = page with { Rows = length == slice.Length ? slice : slice[..length], OlderAvailable = length < matches.Count } };
    }

    private static int RowBytes(HistoryRow row) => JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length;
    private static long Remaining(ApiResult result) => PipeFrame.MaximumPayload - (ApiWire.Frame(PipeFrame.Result,result).Length - sizeof(byte));

    internal static bool Selected(ActivityRequest request,PairDef pair) => (request.Pair==null || request.Pair==pair.Id) &&
        (string.IsNullOrEmpty(request.Account) || request.Account==pair.ConnectionId);

    /// <summary>Whether the selection can include current work.</summary>
    public static bool Eligible(ActivityQuery q) => q.Span == null && q.Show != ActivityFilter.Runs && q.Since <= DateTime.Now && q.Until > DateTime.Now;
    /// <summary>Whether a running member can be executing or reporting file work.</summary>
    public static bool Executing(PairInfo pair) => pair.Running && pair.CurrentLog != null && pair.Activity?.Kind is
        K.Apply or K.Upload or K.Download or K.FinishUpload or K.Move or K.Delete or K.FreeSpace or K.PlaceOnline or K.Record or K.WaitForDropbox;

    /// <summary>Only an accepted current reply repaints. Stale selections, log rotations and scrolls are silent.</summary>
    public static async Task<bool> Sample(ActivityRequest selection,int take,(int First,int Count) view,Func<ActivityRequest,Task<ApiResult>> send,
        Func<IEnumerable<PairInfo>> current,Func<bool> valid,Action<ActivityPage> paint,Action<string> error,CancellationToken ct,
        ActivityPage? prior=null,List<long>? above=null,int move=0,int recorded=0) {
        if (ProgressRequest(selection,take,view.First,view.Count,prior,above,move,recorded) is not {} request) return false;
        ActivityPage? page=null;
        try {
            var reply=await send(request);
            if(reply.Status==ApiResult.Faults.Stale) return false;
            if(reply.IsOk()) page=ApiExchange.Optional<ActivityPage>(reply);
        } catch(Exception e) when(e is IOException or InvalidDataException or TimeoutException or JsonException or System.ComponentModel.WarningException or InvalidOperationException or UnauthorizedAccessException) { page=null; }
        if(ct.IsCancellationRequested || !valid()) return false;
        if(page?.Next?.Query == null || page.Rows == null || page.Rows.Length>take || page.Rows.Any(r=>r?.Line?.IsWorking!=true)) {
            error(ClientText.Get(ClientKey.ActivityUnreadable)); return false;
        }
        if(page.Next.Action!=ActivityRead.Progress || page.Next.Before!=request.Before || page.Next.Take!=take || page.Next.First!=view.First ||
            page.Next.Count!=view.Count || !SameSelection(page.Next,request)) return false;
        var logs=current().Select(p=>(p.Definition.Id,p.CurrentLog)).ToHashSet();
        if(page.Rows.Any(r=>!logs.Contains((r.Line.Pair!,r.Line.Log)))) return false;
        paint(page); return true;
    }

    /// <summary>One cancellable sampling lifetime per visible selection; no queued ticks or status publications.</summary>
    public static void FollowProgress(ref CancellationTokenSource? source,bool active,CancellationToken token,Func<CancellationToken,Task> sample) {
        if (!active || source?.IsCancellationRequested == true) { source?.Cancel(); source?.Dispose(); source=null; }
        if (!active || source != null) return;
        source=CancellationTokenSource.CreateLinkedTokenSource(token);
        _=Read(source.Token);
        async Task Read(CancellationToken ct) {
            try {
                while (!ct.IsCancellationRequested) {
                    await sample(ct);
                    await Task.Delay(TimeSpan.FromSeconds(ActivityFilter.ProgressPeriod),ct); // Visible progress cadence, not a transfer timeout.
                }
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }

    /// <summary>Use one exclusive ordinal boundary, leaving all physical bookmarks alone.</summary>
    public static ActivityRequest? ProgressRequest(ActivityRequest selection,int take,int first,int count,ActivityPage? current=null,
        List<long>? above=null,int move=0,int recorded=0) {
        if (!Eligible(selection.Query) || take <= 0) return null;
        long? before=above is { Count: > 0 } ? above[^1] : null;
        if (move > 0) {
            if (current == null || current.Rows.Length == 0) return null;
            int keep=!current.OlderAvailable && recorded==0 ? 1 : 0;
            int drop=Math.Min(move,current.Rows.Length-keep);
            if (drop == 0) return null;
            before=current.Rows[drop-1].Line.Sequence;
        } else if (move < 0) {
            if (above == null || above.Count == 0) return null;
            before=above.Count+move > 0 ? above[above.Count+move-1] : null;
        }
        return new(ActivityRead.Progress,selection.Query,selection.Account,selection.Pair,Before:before,Take:take,First:first,Count:count);
    }

    /// <summary>Commit only an accepted scroll, then fill remaining places from the recorded window.</summary>
    public static T[] AcceptProgress<T>(ActivityPage? sample,IEnumerable<T> recorded,int take,Func<HistoryRow,T> create,
        List<long>? above=null,ActivityPage? prior=null) {
        if (above != null && sample != null && sample.Next.Before != (above.Count==0 ? null : (long?)above[^1])) {
            if (sample.Next.Before is not {} boundary) above.Clear();
            else if (above.Count!=0 && boundary > above[^1]) {
                while (above.Count!=0 && above[^1]!=boundary) above.RemoveAt(above.Count-1);
            } else foreach(var row in prior!.Rows) { above.Add(row.Line.Sequence); if(row.Line.Sequence==boundary) break; }
        }
        var working=(sample?.Rows ?? []).Select(create);
        return (sample?.OlderAvailable == true ? working : working.Concat(recorded)).Take(take).ToArray();
    }

    /// <summary>Compare query contents without physical cursors or collection identity.</summary>
    public static bool SameSelection(ActivityRequest? a,ActivityRequest b) => a != null && a.Account==b.Account && a.Pair==b.Pair && a.DetailLog==b.DetailLog &&
        a.Query.Operations.SetEquals(b.Query.Operations) && a.Query.Types.SetEquals(b.Query.Types) &&
        (a.Query with { Operations=b.Query.Operations, Types=b.Query.Types })==b.Query;

    private static bool ValidQuery(ActivityRequest request) {
        var query = request.Query;
        if (query.Until <= query.Since || query.Search == null || query.Operations == null || query.Types == null ||
            query.Show is not (ActivityFilter.FileChanges or ActivityFilter.Runs or ActivityFilter.AllActivity) ||
            query.Operations.Any(op => !ActivityMatch.Operations.Any(choice => choice.Key == op)) || query.Types.Any(t => !Enum.IsDefined(t)) ||
            query.Category is < RunHistory.Upload or > RunHistory.Move || (query.Span == null) != (request.DetailLog == null) ||
            query.Span is {} run && (request.Pair == null || string.IsNullOrEmpty(request.DetailLog) || !Kind(run.Kind) ||
                run.Trigger == null || string.IsNullOrEmpty(run.Outcome) || run.Start == default) ||
            request.PreviousDay is {} day && (day != day.Date || day >= query.Since) ||
            (query.SpanEnd != null && (query.Span == null || query.SpanEnd <= 0))) return false;
        return true;
    }

    // Admission checks each bookmark against the sources and bounds established by this same request.
    private bool Select(ActivityRequest request,IReadOnlyList<PairInfo> pairs) {
        static bool Markers(Dictionary<string,DateTimeOffset>? ends) => ends == null || ends.All(x => Kind(x.Key) && x.Value != default);
        if (!ValidQuery(request) || request.Action == ActivityRead.Progress || request.Before != null || request.Take != null || request.First != null || request.Count != null) return false;
        if (request.Action == ActivityRead.Open)
            return request.Positions == null && request.Anchor == null && request.Prefix == null && request.Growth == null && request.PreviousDay == null;
        if (request.Positions == null || request.Anchor == null || request.Anchor.Length > capacity || request.Prefix?.Length > capacity ||
            request.Prefix is { Length: 0 } || !Enum.IsDefined(request.Action) ||
            request.Action == ActivityRead.Older && request.Anchor.Length + (request.Prefix?.Length ?? 0) > capacity ||
            request.Action == ActivityRead.Retry && request.Prefix != null ||
            request.Growth != null && (request.Action != ActivityRead.Newer || request.Prefix != null)) return false;
        if (request.DetailLog != null && request.Positions.Length != 1 ||
            request.Action == ActivityRead.Older && !request.Positions.Any(p => p?.Head != null) ||
            request.Action == ActivityRead.Retry && !request.Positions.Any(p => p?.Fault != null)) return false;
        static bool ValidFailure(HistoryPosition pos) => pos.FailedRead is not {} f ? pos.Fault == null :
            !string.IsNullOrEmpty(pos.Fault) && f.Pair == pos.Pair && f.Log == pos.Log && f.After >= 0 && !(f.End < f.After) &&
            (f.Older == null ? f.End != null && f.After <= pos.Forward : f.After == 0 && f.Older.Before is not < 0 && !(f.Older.Before > pos.Forward));
        foreach (var pos in request.Positions) {
            if (pos == null || string.IsNullOrEmpty(pos.Pair) || string.IsNullOrEmpty(pos.Log) || !names.ContainsKey(pos.Pair) ||
                request.DetailLog != null && request.DetailLog != pos.Log || pos.End < 0 || pos.Forward < 0 || pos.End > pos.Forward ||
                pos.Before < 0 || pos.Before > pos.Forward || (pos.Head == null) != (pos.HeadAt == null) ||
                pos.Head is {} head && (head.Pair != pos.Pair || head.Log != pos.Log || head.RecordEnd != pos.Before || head.RecordStart < 0 || head.RecordStart >= pos.Before) ||
                !Markers(pos.Ended) || !Markers(pos.LiveEnded) || pos.Head == null && pos.Before != 0 && pos.Fault == null ||
                !ValidFailure(pos) || pos.End == null && (pos.Fault == null || pos.Forward != 0) ||
                query.SpanEnd is {} limit && pos.End != null && (pos.End != limit || pos.Forward != limit) ||
                !sources.TryAdd((pos.Pair,pos.Log),new(pos.Pair,pos.Log,pos.Current,pos))) return false;
        }
        var lower = sources.ToDictionary(x => x.Key,x => x.Value.Before ?? 0);
        foreach (var key in (request.Prefix ?? []).Concat(request.Anchor).Reverse()) {
            if (!lower.TryGetValue((key.Pair,key.Log),out var before) || key.RecordStart < before || key.RecordEnd <= key.RecordStart ||
                key.RecordEnd > sources[(key.Pair,key.Log)].Forward) return false;
            lower[(key.Pair,key.Log)] = key.RecordEnd;
        }
        if (request.Growth is not {} g) return true;
        if (sources.TryGetValue((g.Pair,g.Log),out var source)) return !source.Closed && g.End > source.Forward;
        return query.Span == null && g.End == null && !string.IsNullOrEmpty(g.Log) && pairs.Any(p => p.Definition.Id == g.Pair && p.CurrentLog == g.Log)
            && sources.TryAdd((g.Pair,g.Log),new(g.Pair,g.Log,true,null));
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
            if (!item.Open) run = run with { Outcome = RunHistory.Unexpected };
        } else if (run != null && backwards != null) {
            if (backwards.Value) s.Ends[run.Kind] = run.Start;
            else {
                s.LiveEnds.TryAdd(run.Kind,run.Start);
                rows.RemoveAll(r => r.Line.Pair == s.Pair && r.Line.Log == s.Log && r.Run is { Outcome: RunHistory.Running } prior &&
                    prior.Kind == run.Kind && prior.Start == run.Start);
            }
        }
        if(evt.Kind==RunEventKind.Stage ? run==null || query.Show==ActivityFilter.FileChanges : query.Show==ActivityFilter.Runs || query.Show==ActivityFilter.FileChanges && (!line.IsPerFile || RunEventText.IsExplorerStatusFailure(evt)))return null;
        if(!ActivityFilter.InPeriod(line,run,query.Since,query.Until))return null;
        return Filter(query,line,run,names[s.Pair],device,bin);
    }
    private static HistoryRow? Filter(ActivityQuery query,RunLine line,RunHistory? run,string name,string device,string bin) {
        var evt=line.Event;
        if(query.Path?.Matches(evt.Path)==false || query.Category is {} category && RunHistory.Category(evt)!=category || !ActivityMatch.Matches(evt,query.Operations,query.Types))return null;
        return Matches(line,run,name,query.Search,device,bin)?new(line,run,name):null;
    }
    /// <summary>Whether the given line matches the search text through its recorded and shown words.</summary>
    public static bool Matches(RunLine line,RunHistory? run,string pair,string search,string device,string bin) {
        bool Has(string text)=>text.Contains(search,StringComparison.CurrentCultureIgnoreCase);
        return search.Length==0 || Has(pair) || Has(line.Event.Kind.ToString()) || (run==null
            ? Has(line.Text) || Has(RunLineText.Subtitle(line,null,device,bin)) || !line.IsPerFile && Has(RunLineText.Title(line,null))
            : Has(run.Kind) || Has(run.Outcome) || Has(RunLineText.Title(line,run)+" "+RunLineText.Subtitle(line,run,device,bin)+" "+RunLineText.Detail(line,run)));
    }
    /// <summary>Wait from the consumed position; read through each available boundary before watching again.</summary>
    public static async Task FollowLog(string pair,string log,long generation,Func<Watch,CancellationToken,Task<Wake>> watch,
        Func<long> position,Func<long,bool,Task<bool>> readThrough,Action<string> fail,CancellationToken ct){
        bool available=true;
        while(!ct.IsCancellationRequested){
            var wake=await watch(new(generation,pair,log,available?position():null),ct);ct.ThrowIfCancellationRequested();
            generation=wake.Generation;available=wake.Available;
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
            var input = new RunLines(s.Pair,s.Log,ShowFiles:true,End:s.End == null ? query.SpanEnd : s.Forward,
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
                var input = new RunLines(s.Pair,s.Log,after,true,s.Forward);
                var result = await read(input,ct,previous);
                ct.ThrowIfCancellationRequested();
                if (!result.IsOk() || ApiExchange.Optional<LinePage>(result) is not {} page || page.Position <= after) {
                    s.Error ??= result.IsOk() ? ApiResult.Faults.Malformed : result.Status;
                    s.FailedRead ??= input;
                    return false;
                }
                foreach (var entry in page.Items)
                    if (RunHistory.Read(entry.Event) is {} marker && marker.Kind == retired.Kind)
                        return marker.Start != retired.Start || marker.Outcome == RunHistory.Running;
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
                    if (starts.TryGetValue(terminal.Kind,out var node) && node.Value.Run!.Start == terminal.Start) {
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

    private ApiResult Capture(ActivityRequest request, string? reason, int top, int incoming) {
        if (sources.Values.Any(s => s.Error == ApiResult.Faults.Invalid)) return new(ApiResult.Faults.Invalid);
        var keys = rows.Select(r => new HistoryKey(r.Line.Pair!,r.Line.Log!,r.Line.RecordStart!.Value,r.Line.RecordEnd!.Value)).ToArray();
        int first = 0, end = keys.Length;
        var sizes = rows.Select((row,i) => RowBytes(row) +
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
            long required = bytes + (count == 0 ? 0 : count-1) * 2;
            if (count <= capacity && required <= Remaining(result)) {
                next = next with { Anchor = keys[first..end] };
                if (Fit(next)) {
                    var reply = result with { Value = page with { Rows = rows.GetRange(first,count).ToArray(), Next = next } };
                    if (Remaining(reply) >= 0) return reply;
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
        using var catalog = CliCatalogResource.Load(typeof(ResourceNames).Assembly,ResourceNames.Cli);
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
            else if ((s.HeadKey != null || s.Before == 0 || failed.After < s.Before) && failed.End is {} through && s.HeadKey?.RecordEnd != through &&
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
