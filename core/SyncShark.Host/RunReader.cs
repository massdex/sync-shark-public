using System.Runtime.CompilerServices;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Reads the run logs of this device, or those downloaded from another one into the folder given.</summary>
internal sealed class RunReader(Host host, LogFiles files, string? downloaded = null)
{
    private string Logs => downloaded ?? host.Logs;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> lastRepairs = new();
    internal void Evict(string id) => lastRepairs.TryRemove(id, out _);
    internal async Task<(SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> History(string id,CancellationToken ct) {
        if (!lastRepairs.TryGetValue(id,out var prior)) {
            prior = await History(files,host.Logs,id,host.Settings.StreamCopyBufferBytes,ct);
            if (prior.Complete) lastRepairs.TryAdd(id,prior);
        }
        var live = host.CurrentLog(id)?.Snapshot.Last;
        if (live != null && (prior.Latest == null || live.EndTime >= prior.Latest.EndTime)) prior.Latest = live;
        if (host.Progress(id)?.LastRepairEnd is {} at && (prior.Success == null || at>prior.Success)) prior.Success = at;
        return prior;
    }
    internal async IAsyncEnumerable<(string,RunInfo)> Runs(RunList input,[EnumeratorCancellation]CancellationToken ct) {
        await Task.CompletedTask;
        IEnumerable<RunInfo> Window(){
            RunInfo? previous=null;
            // Filesystems may truncate the last write to a whole second.
            var cutoff=input.Since is {} since ? DateTimeOffset.FromUnixTimeSeconds(since.ToUnixTimeSeconds()) : (DateTimeOffset?)null;
            foreach(var (id,file) in files.Retained(Logs,input.Pair)) {
                ct.ThrowIfCancellationRequested();
                var current=host.CurrentLog(input.Pair);
                bool active=current?.Id==id;
                if(!active && cutoff.HasValue && file.LastWriteTimeUtc < cutoff && file.LastWriteTimeUtc > DateTime.FromFileTimeUtc(0)) {
                    if(file.Length!=0 && (previous==null || file.LastWriteTimeUtc>previous.PreviousUtc))
                        previous=new(id,file.CreationTimeUtc,false,PreviousUtc:file.LastWriteTimeUtc);
                    continue;
                }
                yield return new(id,file.CreationTimeUtc,active);
            }
            if(previous!=null)yield return previous;
        }
        foreach(var row in Window().OrderByDescending(r=>r.CreationUtc).ThenBy(r=>r.Log,StringComparer.Ordinal)) {
            var key=NewestFirst(row.CreationUtc,row.Log);
            if(string.CompareOrdinal(key,input.After)>0) yield return (key,row);
        }
    }
    internal static async Task<(SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> History(LogFiles files,string folder,string pair,int buffer,CancellationToken ct) {
        SyncShark.Cli.Shared.Api.RepairSpan? latest = null; DateTimeOffset? success = null; bool complete = true;
        try {
            foreach (var (id,file) in files.Retained(folder,pair)) {
                long from = 0; (long Position, DateTimeOffset Time)? start = null;
                try {
                    await foreach (var (line,valid,next) in files.Positioned(file.FullName,0,file.Length,buffer,ct)) {
                        var position = from; from = next;
                        // shortcut: a tear may hide a Repair boundary; recover its span only after a fresh start.
                        if (valid && line == null) { start = null; continue; }
                        if (!valid || !RunEvent.TryParseStored(line,out var at,out var evt)) { complete = false; start = null; }
                        else if (evt.FullRepair) {
                            if (evt.Outcome == LogLine.InProgressOutcome) start = (position,at);
                            if (evt.Outcome == LogLine.EndedOutcome) {
                                if (start is {} marker && (latest == null || at >= latest.EndTime)) latest = new(id,marker.Position,next,at,evt.RepairEnd,marker.Time);
                                if (evt.SuccessfulRepairEnd && (success == null || at > success)) success = at;
                                start = null;
                            }
                        }
                    }
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { complete = false; }
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { complete = false; }
        return (latest,success,complete);
    }

    internal static string NewestFirst(DateTime at,string log) => (DateTime.MaxValue.Ticks-at.Ticks).ToString("D19",System.Globalization.CultureInfo.InvariantCulture)+":"+log;
    internal static int Size(LogLineInfo row) => JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length + 1;
    internal static int Envelope(bool since,bool older) => ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Unrepresentable,
        new LinePage([],long.MaxValue,long.MaxValue,since ? DateTimeOffset.MaxValue : null,long.MaxValue,older ? new(long.MaxValue) : null))).Length;

    internal Task<ApiResult> Lines(RunLines input,CancellationToken ct,Func<DateTime,Task>? previous=null) =>
        Read(input,ct,previous,null,null,null,null,null,null);

    // One read owns validation, the snapshot end fence, the cursor direction and the reply byte budget; every early return reports the same page position.
    internal async Task<ApiResult> Read(RunLines input,CancellationToken ct,Func<DateTime,Task>? previous,ActivityIndex? index,
        ActivityRequest? request,string? name,Func<string,bool>? field,Func<string,bool>? label,ActivityBlockWindow? window) {
        if (!Guid.TryParseExact(input.Log,ResourceNames.IdFormat,out _) || input.After < 0 || input.End < input.After || input.Until < input.Since ||
            input.Older != null && (input.After != 0 || input.Older.Before < 0)) return new(ApiResult.Invalid);
        var path = files.Resolve(Logs,input.Pair,input.Log);
        if (path == null) return new(ApiResult.Invalid);
        try {
            // No log of another device is written here, also when a pair has the same ID on both.
            var log = downloaded == null ? host.CurrentLog(input.Pair) : null;
            var snapshot = (log?.Id == input.Log ? log : null)?.Snapshot;
            if (snapshot is { Available:false }) return new(ApiResult.Unreadable);
            long end = snapshot?.Position ?? new FileInfo(path).Length;
            bool older=input.Older!=null;
            if (input.End>end) return new(ApiResult.Unreadable);
            if (input.Older?.Before>(input.End??end)) return new(ApiResult.Invalid);
            end=Math.Min(end,input.End??end);
            if (input.After>end) return new(ApiResult.Invalid);
            if(index!=null && (older && input.End==null || !older && request!.Growth is {} growth && growth.Pair==input.Pair && growth.Log==input.Log && input.End==growth.End))
                index.Request(path,end);
            if(!older || index==null || !index.Available(path))return await Slice(null,null,null);
            using var source=LogFiles.ReadLog(path);
            if(source.Length<end)return new(ApiResult.Unreadable);
            FileStream? copy=null;
            ActivityIndex.Prefix? prefix;
            try {
                var stamp=LogFiles.Stamp(source);
                copy=LogFiles.ReadLog(path+ResourceNames.ActivitySuffix);
                prefix=index.Pin(path,stamp,copy);
            } catch(Exception e) when(ActivityIndex.Failure(e)) {
                ActivityIndex.Report(e);
                prefix=null;
            }
            using(copy) return await Slice(prefix,source,copy);

            // A derived fault abandons this whole slice, not just its unconsumed portion. The outer snapshot stays fixed.
            async Task<ApiResult> Slice(ActivityIndex.Prefix? prefix,FileStream? original,FileStream? projection) {
                window?.Bind(prefix);
                var items = new List<LogLineInfo>();
                long from=older ? input.Older!.Before??end : input.After, position=from;
                int capacity=host.Settings.StoragePageSize;
                long covered=prefix?.End ?? 0;
                DateTimeOffset? prior = null;
                LinePage Page(bool more) => older ? new(items,end,null,prior,end,new(more ? position : null)) : new(items,position,more ? position : null,prior,more ? end : null);
                // Both the log and its index ask these two, so they show the same rows.
                bool InPeriod(long ticks) => !(ticks<input.Since?.UtcTicks || ticks>=input.Until?.UtcTicks);
                bool NewestEarlier(long ticks,bool scoped) => (!older || scoped) && ticks<input.Since?.UtcTicks && (prior==null || ticks>prior.Value.UtcTicks);
                async ValueTask Earlier(DateTimeOffset at) {
                    ct.ThrowIfCancellationRequested();
                    if(previous!=null && (prior==null || at.LocalDateTime.Date>prior.Value.LocalDateTime.Date)) await previous(at.LocalDateTime.Date);
                    prior=at;
                }
                var envelope=Envelope(input.Since.HasValue,older);
                var records=older ? files.Backward(path,from,host.Settings.LogReadBufferBytes,ct) : files.Positioned(path,from,end,host.Settings.LogReadBufferBytes,ct,bounded:true);
                var bytes = envelope;
                var status=ApiResult.Ok;
                if (prefix!=null && from<=covered) return await Indexed();
                await foreach (var record in records) {
                    var (text,valid,next)=record;
                    if(record.Oversized){
                        if(!older)return new(ApiResult.Unrepresentable,Page(false));
                        status=ApiResult.Unrepresentable;
                    }
                    if(older && !valid && next==from) {
                        if(input.Older!.Before.HasValue || input.End.HasValue) return new(ApiResult.Invalid);
                        continue;
                    }
                    if (!valid || text != null) {
                        if (!valid || !RunEvent.TryParseStored(text,out var at,out var evt)) {
                            if(!older) return new(ApiResult.Malformed,Page(false));
                            status=ApiResult.Malformed;
                        } else {
                            bool scoped = input.Scope?.Matches(evt.Path) ?? true;
                            if(NewestEarlier(at.UtcTicks,scoped)) await Earlier(at);
                            RunHistory? run;
                            try {run=input.RunWindow || older || previous != null ? RunHistory.Read(evt) : null;}
                            catch(Exception e) when(e is FormatException or JsonException){return new(ApiResult.Malformed,Page(false));}
                            bool open=run?.Outcome==RunHistory.Running && log?.Id==input.Log && log.IsOpen(run);
                            // A terminal marker can settle an in-period Start even after the clock went backwards.
                            bool inWindow = older && run != null || (run?.InWindow(at,input.Since,input.Until,open) ?? InPeriod(at.UtcTicks));
                            if ((older || inWindow) && (input.ShowFiles || evt.Kind != RunEventKind.Effect) && (scoped || previous != null && run != null)) {
                                var row = new LogLineInfo(at,evt,older ? position : next,open,older ? next : position);
                                var size = Size(row);
                                // Date filtering must not hide a record that cannot fit even in an empty reply.
                                if ((inWindow ? bytes : envelope) + size > PipeFrame.MaximumPayload) {
                                    if(inWindow && position!=from && size<=PipeFrame.MaximumPayload)return new(status,Page(true));
                                    if(!older)return new(ApiResult.Unrepresentable,Page(false));
                                    status=ApiResult.Unrepresentable;
                                } else if (inWindow) {
                                    items.Add(row);
                                    bytes += size;
                                }
                            }
                        }
                    }
                    position = next;
                    if (older && (items.Count==host.Settings.StoragePageSize || input.Older!.Search && from-position>=host.Settings.LogReadBufferBytes)) break;
                    if(prefix!=null && position==covered && status==ApiResult.Ok && bytes+(capacity-items.Count)*index!.Bound<=PipeFrame.MaximumPayload)
                        return await Indexed();
                }
                return new(status,Page(older ? position>0 : position<end && position>from));

                // Verified descriptors continue the raw tail's cursor, admitted count and prior day; any doubt replays the whole slice raw.
                async Task<ApiResult> Indexed() {
                    var query=request!.Query;
                    bool pairMatches=label!(name!);
                    int admitted=items.Count;
                    long sliceStart=from;
                    // Only the first slice can replay raw or fail an original read at this request's Retry cursor.
                    async Task<ApiResult> RestartSlice() {
                        if(sliceStart==from)return await Slice(null,null,null);
                        position=sliceStart;
                        return new(ApiResult.Ok,Page(true));
                    }
                    while(position>0 && admitted<capacity) {
                        ct.ThrowIfCancellationRequested();
                        var block=prefix!.Find(position);
                        if(position==block.End && !block.Markers && (block.Min>=input.Until?.UtcTicks || block.Max<input.Since?.UtcTicks && block.Max<=prior?.UtcTicks)) {
                            position=block.Start;
                            continue;
                        }
                        ReadOnlyMemory<byte> data;
                        try { data=await block.Body(window!,projection!,ct); }
                        catch(Exception e) when(ActivityIndex.Failure(e)) {
                            ActivityIndex.Report(e);
                            return await RestartSlice();
                        }
                        long origin=block.Origin(host.Settings.LogReadBufferBytes);
                        var payload=block.Payload(data);
                        for(int i=block.Count-1;i>=0 && admitted<capacity;i--) {
                            ct.ThrowIfCancellationRequested();
                            var row=block.Descriptor(data,i);
                            if(origin+row.End>position)continue;
                            if(origin+row.End!=position)return await RestartSlice();
                            bool scoped=row.Scoped(input.Scope,payload);
                            if(NewestEarlier(row.Ticks,scoped))
                                await Earlier(new DateTimeOffset(row.Ticks,TimeSpan.Zero));
                            long start=origin+row.Start;
                            if(row.IsMarker || (input.ShowFiles || row.Kind!=RunEventKind.Effect) && scoped && InPeriod(row.Ticks)) {
                                admitted++;
                                if(row.IsMarker || row.Candidate(query,pairMatches,label,field!,payload,i==0 ? 0 : block.Descriptor(data,i-1).TitleEnd)) {
                                    if(sliceStart!=from)return await RestartSlice();
                                    var text=await LogFiles.Original(original!,start,position,ct);
                                    if(!RunEvent.TryParseStored(text,out var actual,out var evt))return new(ApiResult.Malformed,Page(false));
                                    RunHistory? marker;
                                    try { marker=RunHistory.Read(evt); }
                                    catch(Exception e) when(e is FormatException or JsonException) { return new(ApiResult.Malformed,Page(false)); }
                                    items.Add(new(actual,evt,position,marker?.Outcome==RunHistory.Running && log?.Id==input.Log && log.IsOpen(marker),start));
                                }
                            }
                            position=start;
                        }
                        if(admitted<capacity && position!=block.Start)return await RestartSlice();
                        if(admitted==capacity && items.Count==0) {
                            sliceStart=position;
                            admitted=0;
                        }
                    }
                    return new(ApiResult.Ok,Page(position>0));
                }
            }
        } catch (Exception e) when (e is JsonException or FormatException) { return new(ApiResult.Malformed); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(ApiResult.Missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(ApiResult.Unreadable); }
    }
}
