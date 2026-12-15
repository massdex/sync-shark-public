using System.Runtime.CompilerServices;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

internal sealed class RunReader(Host host, LogFiles files)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> lastRepairs = new();
    internal void Evict(string id) => lastRepairs.TryRemove(id, out _);
    internal async Task<(SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> History(string id,CancellationToken ct) {
        if (!lastRepairs.TryGetValue(id,out var prior)) {
            prior = await files.History(host.Logs,id,host.Settings.LogReadBufferBytes,ct);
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
            foreach(var (id,file) in files.Retained(host.Logs,input.Pair)) {
                ct.ThrowIfCancellationRequested();var current=host.CurrentLog(input.Pair);bool active=current?.Id==id;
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
            var key=(DateTime.MaxValue.Ticks-row.CreationUtc.Ticks).ToString("D19",System.Globalization.CultureInfo.InvariantCulture)+":"+row.Log;
            if(string.CompareOrdinal(key,input.After)>0) yield return (key,row);
        }
    }
    // One read owns validation, the snapshot end fence, the cursor direction and the reply byte budget; every early return reports the same page position.
    internal async Task<ApiResult> Lines(RunLines input,CancellationToken ct,Func<DateTime,Task>? previous=null) {
        if (!Guid.TryParseExact(input.Log,ResourceNames.IdFormat,out _) || input.After < 0 || input.End < input.After || input.Until < input.Since ||
            input.Older != null && (input.After != 0 || input.Older.Before < 0)) return new(ApiResult.Invalid);
        var path = files.Resolve(host.Logs,input.Pair,input.Log); if (path == null) return new(ApiResult.Invalid);
        try {
            var log = host.CurrentLog(input.Pair); var snapshot = (log?.Id == input.Log ? log : null)?.Snapshot;
            if (snapshot is { Available:false }) return new(ApiResult.Unreadable);
            long end = snapshot?.Position ?? new FileInfo(path).Length;
            bool older=input.Older!=null;
            if (input.End>end) return new(ApiResult.Unreadable);
            if (input.Older?.Before>(input.End??end)) return new(ApiResult.Invalid);
            end=Math.Min(end,input.End??end);
            if (input.After>end) return new(ApiResult.Invalid);
            var items = new List<LogLineInfo>(); long from=older ? input.Older!.Before??end : input.After, position=from;
            DateTimeOffset? prior = null;
            LinePage Page(bool more) => older ? new(items,end,null,prior,end,new(more ? position : null)) : new(items,position,more ? position : null,prior,more ? end : null);
            var envelope = ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Unrepresentable,new LinePage([],long.MaxValue,long.MaxValue,input.Since.HasValue ? DateTimeOffset.MaxValue : null,long.MaxValue,older ? new(long.MaxValue) : null))).Length;
            var records=older ? files.Backward(path,from,host.Settings.LogReadBufferBytes,ct) : files.Positioned(path,from,end,host.Settings.LogReadBufferBytes,ct,bounded:true);
            var bytes = envelope;
            var status=ApiResult.Ok;
            await foreach (var record in records) {
                var (text,valid,next)=record;
                if(record.Oversized){if(!older)return new(ApiResult.Unrepresentable,Page(false));status=ApiResult.Unrepresentable;}
                if(older && !valid && next==from) { if(input.Older!.Before.HasValue || input.End.HasValue) return new(ApiResult.Invalid); continue; }
                if (!valid || text != null) {
                    if (!valid || !RunEvent.TryParseStored(text,out var at,out var evt)) {
                        if(!older) return new(ApiResult.Malformed,Page(false));
                        status=ApiResult.Malformed;
                    } else {
                        bool scoped = input.Scope?.Matches(evt.Path) ?? true;
                        if (at < input.Since && (!older || scoped) && (prior == null || at > prior)) {
                            if (previous != null && (prior == null || at.LocalDateTime.Date > prior.Value.LocalDateTime.Date))
                                await previous(at.LocalDateTime.Date);
                            prior = at;
                        }
                        RunHistory? run;
                        try {run=input.RunWindow || older || previous != null ? RunHistory.Read(evt) : null;}
                        catch(Exception e) when(e is FormatException or JsonException){return new(ApiResult.Malformed,Page(false));}
                        bool open=run?.Outcome==RunHistory.Running && log?.Id==input.Log && log.IsOpen(run);
                        // A terminal marker can settle an in-period Start even after the clock went backwards.
                        bool inWindow = older && run != null || (run?.InWindow(at,input.Since,input.Until,open) ?? !(at < input.Since || at >= input.Until));
                        if ((older || inWindow) && (input.ShowFiles || evt.Kind != RunEventKind.Effect) && (scoped || previous != null && run != null)) {
                            var row = new LogLineInfo(at,evt,older ? position : next,open,older ? next : position);
                            var size = JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length + 1;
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
            }
            return new(status,Page(older ? position>0 : position<end && position>from));
        } catch (Exception e) when (e is JsonException or FormatException) { return new(ApiResult.Malformed); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(ApiResult.Missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(ApiResult.Unreadable); }
    }
}
