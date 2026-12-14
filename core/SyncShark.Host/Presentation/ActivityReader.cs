using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host.Presentation;

/// <summary>Merge only the next eligible head of each physical log. Within one log the byte cursor, never its clock, advances.</summary>
public sealed class ActivityReader(ActivityQuery query,int capacity,string device,string bin,Func<RunLines,CancellationToken,Task<ApiResult>> read)
{
    private sealed class Source(string pair,string log,bool current,HistoryPosition? resume) {
        internal readonly string Pair=pair, Log=log;
        internal bool NewSource, Current=current, Closed, Done=resume?.Before==0;
        internal long? End=resume?.End, Before=resume?.Before;
        internal long Forward=resume?.Forward??0;
        internal string? Error;
        internal long? RetryBefore;
        internal bool ReadingFailedRange;
        internal readonly Dictionary<string,DateTimeOffset> LiveEnds=resume?.LiveEnded is {} live?new(live):[];
        internal Queue<LogLineInfo> Raw=new();
        internal HistoryRow? Head;
        internal readonly LinkedList<HistoryRow> Displaced=new();
        internal long? LiveBefore=resume?.LiveBefore;
        // The writer has at most one outstanding Start of each kind within a log.
        internal readonly Dictionary<string,DateTimeOffset> Ends=resume?.Ended is {} ends?new(ends):[];
    }
    private readonly Dictionary<(string,string),Source> sources=[];
    // A name belongs to the pair, not to one of its logs: a rename relabels every row of that pair, delivered or pending.
    private readonly Dictionary<string,string> names=[];
    private readonly List<HistoryRow> rows=[];
    private bool restored;
    /// <summary>The visible activity rows in merge order.</summary>
    public IReadOnlyList<HistoryRow> Rows=>rows;
    /// <summary>Whether any source still holds older rows to page in.</summary>
    public bool OlderAvailable=>sources.Values.Any(s=>s.Head!=null);
    /// <summary>Whether the given log was closed and will deliver no more lines.</summary>
    public bool Closed(string pair,string log)=>sources[(pair,log)].Closed;
    /// <summary>Marks the given log closed so following stops at its final lines.</summary>
    public void Close(string pair,string log){var s=sources[(pair,log)];s.Closed=true;s.Current=false;}
    /// <summary>Whether a page is being assembled.</summary>
    public bool Searching {get;private set;}
    /// <summary>Whether the current query found no rows and can find no more.</summary>
    public bool NoMatch=>!Searching && rows.Count==0 && Fault==null && !OlderAvailable;
    private readonly Dictionary<string,string> listFaults=[];
    /// <summary>Whether discovering the available logs failed.</summary>
    public bool ListingFailed=>listFaults.Count!=0;
    /// <summary>Pairs whose log listing failed; passing them to Discover again retries only them and keeps every row and position.</summary>
    public IReadOnlyCollection<string> FailedListings=>listFaults.Keys;
    /// <summary>The first error recorded for any source or log listing.</summary>
    public string? Fault=>listFaults.Values.FirstOrDefault()??sources.Values.Select(s=>s.Error).FirstOrDefault(e=>e!=null);
    /// <summary>The day the next older page can reach, when known.</summary>
    public DateTime? PreviousDay {get;private set;}
    /// <summary>Discover the retained logs once; a fixed detail never lists logs. A missing saved log invalidates the restore, not the new query.</summary>
    public async Task Discover(IEnumerable<PairInfo> pairs,string? detailLog,Func<RunList,CancellationToken,Task<ApiResult>> list,
        IReadOnlyList<HistoryPosition>? saved,CancellationToken ct){
        var logs=new List<(PairInfo Pair,RunInfo Log)>();
        foreach(var p in pairs){var id=p.Definition.Id;listFaults.Remove(id);
            if(detailLog!=null){logs.Add((p,new(detailLog,default,false)));continue;}
            string? after=null;do{
                var result=await list(new(id,after),ct);ct.ThrowIfCancellationRequested();
                if(!result.IsOk() || ApiExchange.Optional<SyncShark.Cli.Shared.Api.Page<RunInfo>>(result) is not {} page){listFaults[id]=result.IsOk()?ApiResult.Faults.Malformed:result.Status;break;}
                foreach(var log in page.Items)logs.Add((p,log));
                if(page.Next!=null && string.CompareOrdinal(page.Next,after)<=0){listFaults[id]=ApiResult.Faults.Malformed;break;}
                if(page.Items.Count==0 && after==null && !p.HistoryReadable)listFaults[id]=ApiResult.Faults.Unreadable;
                after=page.Next;
            }while(after!=null);
        }
        var byKey=saved?.ToDictionary(p=>(p.Pair,p.Log));
        if(byKey!=null && byKey.Keys.Except(logs.Select(x=>(x.Pair.Definition.Id,x.Log.Log))).Any())byKey=null;
        restored=byKey is {Count:>0};
        foreach(var (p,l) in logs)Select(p.Definition.Id,l.Log,p.Definition.Name,l.Current,byKey?.GetValueOrDefault((p.Definition.Id,l.Log)));
    }
    /// <summary>Adds or refreshes one log as a paging source, keeping any supplied resume point.</summary>
    public void Select(string pair,string log,string name,bool current,HistoryPosition? resume=null) {
        if(sources.TryGetValue((pair,log),out var existing)) existing.Current=current;
        else sources.Add((pair,log),new(pair,log,current,resume){NewSource=rows.Count!=0});
        if(names.TryGetValue(pair,out var old) && old==name)return;
        names[pair]=name;if(old==null)return;
        HistoryRow Named(HistoryRow row)=>row.Line.Pair==pair?row with {PairName=name}:row;
        for(int i=0;i<rows.Count;i++)rows[i]=Named(rows[i]);
        foreach(var s in sources.Values.Where(s=>s.Pair==pair)){
            if(s.Head!=null)s.Head=Named(s.Head);
            for(var node=s.Displaced.First;node!=null;node=node.Next)node.Value=Named(node.Value);
        }
    }
    private HistoryPosition[] committed=[];
    /// <summary>Computes resume points for the logs at and after the given visible row.</summary>
    public HistoryPosition[] AfterAnchor(int index) {
        if(index<0 || index>=rows.Count)return committed;
        var resumed=committed.Select(p=>{
            var after=rows.Take(index).LastOrDefault(r=>r.Line.Pair==p.Pair && r.Line.Log==p.Log)?.Line.RecordStart;
            var next=rows.Skip(index).FirstOrDefault(r=>r.Line.Pair==p.Pair && r.Line.Log==p.Log)?.Line.RecordEnd;
            var anchor=after??next??p.Before;if(anchor<=p.End)return p with {Before=anchor};
            // Every historical row of this log on screen lies below a live anchor; resume them from the first one.
            var history=rows.Skip(index).FirstOrDefault(r=>r.Line.Pair==p.Pair && r.Line.Log==p.Log && r.Line.RecordEnd<=p.End)?.Line.RecordEnd;
            // None on screen while history remains: live rows pushed it off the page, so the committed Before may lie below unshown rows.
            return history==null && p.Before<p.End ? null : p with {LiveBefore=anchor,Before=history??p.Before};
        }).ToArray();
        // An empty continuation reopens the newest view: the scroll position is lost, never a row.
        return resumed.Contains(null)?[]:[..resumed.OfType<HistoryPosition>()];
    }
    /// <summary>The resume points committed by the last completed page.</summary>
    public IReadOnlyList<HistoryPosition> Saved=>committed;
    /// <summary>The current resume point of every source that has read a page.</summary>
    public IEnumerable<HistoryPosition> Positions => sources.Values.Where(s=>s.End!=null).Select(s=>{
        var before=s.Head?.Line.RecordEnd??(s.Raw.TryPeek(out var raw)?raw.RecordEnd:null)??s.Before??0;
        // Behind a live head, history rows pushed off the page wait in Displaced, above the history cursor.
        var history=before>s.End?s.Displaced.FirstOrDefault(r=>r.Line.RecordEnd<=s.End)?.Line.RecordEnd??s.Before??0:before;
        return new HistoryPosition(s.Pair,s.Log,s.End!.Value,history,s.Forward,new(s.Ends),new(s.LiveEnds),before>s.End?before:s.LiveBefore);
    });
    /// <summary>Records the reason one log failed to read.</summary>
    public void Failed(string pair,string log,string reason)=>sources[(pair,log)].Error=reason;
    /// <summary>Clears recorded errors so a failed source reads again from its retry point.</summary>
    public void Retry() { foreach(var s in sources.Values.Where(s=>s.Error!=null)){
        if(s.ReadingFailedRange){s.Raw.Clear();s.Head=null;s.Before=s.RetryBefore;s.Done=false;}
        s.Error=null;
    } }
    private HistoryRow? Project(Source s,RunLine line,bool open,bool backwards) {
        var evt=line.Event; var run=RunHistory.Read(evt);
        if(query.Span is {} span) {
            // A detail holds only the rows between its own Start and its own terminal marker, whichever direction meets them.
            if(run is {} own && own.Kind==span.Kind && own.Start==span.Start) {
                if(own.Outcome==RunHistory.Running){if(backwards){s.Raw.Clear();s.Done=true;}}
                else {if(backwards)rows.RemoveAll(r=>r.Line.Pair==s.Pair && r.Line.Log==s.Log);Close(s.Pair,s.Log);}
            }
            return evt.Kind==RunEventKind.Stage || !backwards && s.Closed?null:new(line,null,names[s.Pair]);
        }
        if(line.At?.LocalDateTime is {} at && at<query.Since && (PreviousDay==null || at.Date>PreviousDay)) PreviousDay=at.Date;
        if(run!=null) {
            if(run.Outcome!=RunHistory.Running) {
                if(backwards)s.Ends[run.Kind]=run.Start;
                else if(!s.LiveEnds.ContainsKey(run.Kind))s.LiveEnds[run.Kind]=run.Start;
                rows.RemoveAll(r=>r.Line.Pair==s.Pair && r.Line.Log==s.Log && r.Run is {Outcome:RunHistory.Running} prior && prior.Kind==run.Kind && prior.Start==run.Start);
                for(var node=s.Displaced.First;node!=null;){var next=node.Next;if(node.Value.Run is {Outcome:RunHistory.Running} pending && pending.Kind==run.Kind && pending.Start==run.Start)s.Displaced.Remove(node);node=next;}
                if(s.Head?.Run is {Outcome:RunHistory.Running} head && head.Kind==run.Kind && head.Start==run.Start)s.Head=null;
            } else {
                if(backwards && s.LiveEnds.TryGetValue(run.Kind,out var liveStart) && run.Start==liveStart){s.LiveEnds.Remove(run.Kind);return null;}
                if(s.Ends.TryGetValue(run.Kind,out var start) && start==run.Start)return null;
                if(!open && s.Current)return null;
                if(!open)run=run with { Outcome=RunHistory.Unexpected };
            }
        }
        if(evt.Kind==RunEventKind.Stage ? run==null || query.Show==ActivityFilter.FileChanges : query.Show==ActivityFilter.Runs || query.Show==ActivityFilter.FileChanges && (!line.IsPerFile || RunEventText.IsExplorerStatusFailure(evt)))return null;
        if(!ActivityFilter.InPeriod(line,run,query.Since,query.Until) || query.Path?.Matches(evt.Path)==false || query.Category is {} category && RunHistory.Category(evt)!=category || !ActivityMatch.Matches(evt,query.Operations,query.Types))return null;
        var name=names[s.Pair];return Matches(line,run,name,query.Search,device,bin)?new(line,run,name):null;
    }
    /// <summary>Whether the given line matches the search text through its recorded and shown words.</summary>
    public static bool Matches(RunLine line,RunHistory? run,string pair,string search,string device,string bin) {
        bool Has(string text)=>text.Contains(search,StringComparison.CurrentCultureIgnoreCase);
        return search.Length==0 || Has(pair) || Has(line.Event.Kind.ToString()) || (run==null
            ? Has(line.Text) || Has(RunLineText.Subtitle(line,null,device,bin)) || !line.IsPerFile && Has(RunLineText.Title(line,null))
            : Has(run.Kind) || Has(run.Outcome) || Has(RunLineText.Title(line,run)+" "+RunLineText.Subtitle(line,run,device,bin)+" "+RunLineText.Detail(line,run)));
    }
    private async Task Prime(Source s,CancellationToken ct,Action? progress) {
        while(s.Head==null) {
            ct.ThrowIfCancellationRequested();
            if(s.Displaced.First is {} displaced && (s.LiveBefore==null || displaced.Value.Line.RecordEnd>s.LiveBefore) && (!s.Raw.TryPeek(out var nextRaw) || displaced.Value.Line.RecordEnd>nextRaw.RecordEnd)){s.Head=displaced.Value;s.Displaced.RemoveFirst();continue;}
            if((s.LiveBefore==null || s.Raw.TryPeek(out var first) && first.RecordEnd>s.End) && s.Raw.TryDequeue(out var item)) {
                if(item.RecordEnd is not {} end){s.Error=ApiResult.Faults.Malformed;return;}
                var day=PreviousDay;s.Head=Project(s,new(end,s.Pair,s.Log,item.At,item.Event){RecordEnd=end,RecordStart=item.RecordStart},item.Open,true);
                if(day!=PreviousDay)progress?.Invoke();continue;
            }
            if(s.Error!=null || s.Done && s.LiveBefore==null)return;
            if(s.LiveBefore is {} live){
                var reply=await read(new(s.Pair,s.Log,ShowFiles:true,End:s.Forward,Scope:query.Path,Older:new(live,query.Search.Length!=0)),ct);ct.ThrowIfCancellationRequested();
                if(!reply.IsOk() || ApiExchange.Optional<LinePage>(reply) is not {Older:{} cursor} tail){s.Error=reply.IsOk()?ApiResult.Faults.Malformed:reply.Status;return;}
                s.Raw=new(tail.Items.Where(i=>i.RecordEnd>s.End));s.LiveBefore=cursor.Before>s.End?cursor.Before:null;continue;
            }
            var result = await read(new(s.Pair, s.Log, ShowFiles:true, End:s.End ?? query.SpanEnd,
                Since:query.Span == null ? query.Since.ToUniversalTime() : null,
                Until:query.Span == null ? query.Until.ToUniversalTime() : null,
                Scope:query.Path, Older:new(s.Before, query.Search.Length != 0)), ct);
            ct.ThrowIfCancellationRequested();var page=ApiExchange.Optional<LinePage>(result);
            bool wasRetry=s.ReadingFailedRange;s.ReadingFailedRange=!result.IsOk();if(!result.IsOk()){s.Error=result.Status;s.RetryBefore=s.Before;}
            if(page?.Older==null || page.End==null || s.Before is {} old && page.Older.Before>=old){s.Error??=ApiResult.Faults.Malformed;return;}
            if(s.End==null)s.Forward=page.End.Value;
            s.End=page.End;s.Raw=new(page.Items);
            if (page.PreviousUtc?.LocalDateTime.Date is { } prior && (PreviousDay == null || prior > PreviousDay)) {
                PreviousDay = prior;
                progress?.Invoke();
            }
            if(wasRetry)s.Raw=new(s.Raw.Where(i=>!rows.Any(r=>r.Line.Pair==s.Pair && r.Line.Log==s.Log && r.Line.RecordEnd==i.RecordEnd)));
            if(result.IsOk()){s.Before=page.Older.Before;s.Done=s.Before==null;}
        }
    }
    /// <summary>Follow one selected log from its consumed cursor independently of historical paging.</summary>
    public async Task Follow(string pair,string log,long generation,Func<Watch,CancellationToken,Task<Wake>> watch,Action changed,CancellationToken ct){
        var s=sources[(pair,log)];
        await FollowLog(pair,log,generation,watch,()=>s.Forward,ReadThrough,Fail,ct);
        void Fail(string reason){s.Error=reason;changed();}
        async Task<bool> ReadThrough(long end,bool closed){
            while(s.Forward<end){
                var reply=await read(new(pair,log,s.Forward,true,end,Scope:query.Path),ct);ct.ThrowIfCancellationRequested();var page=ApiExchange.Optional<LinePage>(reply);
                if(page!=null && page.Position>s.Forward){Append(pair,log,page.Items.Select(i=>new RunLine(i.RecordEnd!.Value,pair,log,i.At,i.Event){RecordEnd=i.RecordEnd,RecordStart=i.RecordStart}).ToArray(),page.Position);changed();}
                else if(reply.IsOk()){Fail(ApiResult.Faults.Malformed);return false;}
                if(!reply.IsOk()){Fail(reply.Status);return false;}
            }
            if(rows.Count<capacity && OlderAvailable && !Searching){await Page(false,ct);changed();}
            if(!closed && !s.Closed)return true;
            Close(pair,log);changed();return false;
        }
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
    private static IOrderedEnumerable<HistoryRow> Heads(IEnumerable<HistoryRow> heads)=>heads.OrderByDescending(r=>r.Line.At).ThenBy(r=>r.Line.Pair,StringComparer.Ordinal).ThenBy(r=>r.Line.Log,StringComparer.Ordinal);
    /// <summary>Assembles the next page of rows, forward or older.</summary>
    public async Task Page(bool older,CancellationToken ct,Action? progress=null) {
        Searching=true;
        try {if(older)rows.Clear();
        while(true){
            var sourcesAtStart=sources.Count;
            foreach(var s in sources.Values.ToArray())await Prime(s,ct,progress);
            if(restored && sources.Values.Any(s=>s.Error==ApiResult.Faults.Missing || s.Error==ApiResult.Faults.Invalid)){
                restored=false;rows.Clear();PreviousDay=null;
                foreach(var old in sources.Values.ToArray())sources[(old.Pair,old.Log)]=new(old.Pair,old.Log,old.Current,null);
                continue;
            }
            if(sources.Count!=sourcesAtStart)continue;
            ct.ThrowIfCancellationRequested();
            bool changed=false;
            foreach(var fresh in sources.Values.Where(s=>s.NewSource)){
                if(fresh.Head==null){fresh.NewSource=false;continue;}
                var candidate=fresh.Head;rows.Add(candidate);fresh.Head=null;MergeVisible();
                fresh.NewSource=rows.Contains(candidate);changed|=fresh.NewSource;
            }
            if(changed)continue;
            var next=Heads(sources.Values.Select(s=>s.Head).OfType<HistoryRow>()).FirstOrDefault();
            if(next==null || rows.Count>=capacity){restored=false;committed=Positions.ToArray();return;}
            rows.Add(next);sources[(next.Line.Pair!,next.Line.Log!)].Head=null;
            if(progress!=null && sources[(next.Line.Pair!,next.Line.Log!)].Raw.Count==0)progress();
        } }
        finally {Searching=false;}
    }
    /// <summary>Merges newly delivered live lines into the visible rows.</summary>
    public void Append(string pair,string log,IReadOnlyList<RunLine> lines,long position) {
        var s=sources[(pair,log)];
        foreach(var line in lines){
            if(line.RecordEnd<=s.Forward)continue;
            var row=Project(s,line,true,false);if(row!=null)rows.Add(row);
            if(line.RecordEnd is {} end)s.Forward=end;
        }
        s.Forward=Math.Max(position,s.Forward);
        MergeVisible();
        committed=Positions.ToArray();
    }
    private void MergeVisible(){
        // Each feed is in physical order; only heads of different feeds compete by label.
        var groups=rows.GroupBy(r=>(r.Line.Pair,r.Line.Log)).Select(g=>new Queue<HistoryRow>(g.OrderByDescending(r=>r.Line.RecordEnd))).ToArray();rows.Clear();
        while(rows.Count<capacity){var next=Heads(groups.Where(g=>g.Count!=0).Select(g=>g.Peek())).FirstOrDefault();if(next==null)break;
            rows.Add(next);groups.First(g=>g.TryPeek(out var head)&&ReferenceEquals(head,next)).Dequeue();}
        foreach(var g in groups.Where(g=>g.Count!=0)){
            var first=g.Peek();var feed=sources[(first.Line.Pair!,first.Line.Log!)];
            if(feed.Head!=null)feed.Displaced.AddFirst(feed.Head);
            foreach(var row in g.Reverse())feed.Displaced.AddFirst(row);
            feed.Head=feed.Displaced.First!.Value;feed.Displaced.RemoveFirst();
            // Many live pages can displace more live rows than fit in memory. Their bytes remain in this same log.
            if(feed.Displaced.Count>capacity){
                var spilled=feed.Displaced.FirstOrDefault(r=>r.Line.RecordEnd>feed.End);
                if(spilled!=null){feed.LiveBefore=spilled.Line.RecordEnd;
                    if(feed.Raw.TryPeek(out var pending) && pending.RecordEnd<=feed.End){feed.Before=pending.RecordEnd;feed.Raw.Clear();feed.Done=false;}
                    while(feed.Displaced.First is {} node && node.Value.Line.RecordEnd>feed.End)feed.Displaced.RemoveFirst();}
            }
        }
    }
}
