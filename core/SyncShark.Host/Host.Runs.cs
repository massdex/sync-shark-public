using SyncShark.Core.Act;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SyncShark.Core.Loop;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

public sealed partial class Host
{
    private readonly object changes = new();
    private long generation, lastStatusChange;
    private TaskCompletionSource? wake;
    internal long Generation { get { lock(changes) return generation; } }
    internal void Changed(bool state = true) => Publish(state,state);
    private void Publish(bool advance,bool status) {
        lock(changes) { if (advance) generation++; if (status) lastStatusChange=generation; wake?.TrySetResult(); wake = null; }
    }
    private async Task LaunchNow(PairDef pair,CancellationToken ct,bool repair=false,bool requested=false,Action<RunLog,PairLoop>? onRunner=null)
    {
        if (stopped || pair.LastError == nameof(TextKey.FailDriveRestored)) return;
        if (members.TryGetValue(pair.Id, out var previous) && !previous.Running.IsCompleted) {
            onRunner?.Invoke(previous.Log,previous.Loop);
            return;
        }
        bool accessible=true;
#if WINDOWS
        try { local.RootIdentity(pair.LocalRoot); }
        catch (Exception e) when(LocalErrors.RootReadCause(e) is {} reason) {
            accessible=false; await Store!.Pairs.SetPairErrorAsync(pair.Id,reason.ToString(),ct);
        }
#endif
        if(accessible) { await Sweep(pair, ct); RefreshIcon(pair); } // Registered pairs stay visible in Explorer while paused.
        if (pair.Rules.Paused) return;
        ct.ThrowIfCancellationRequested();
        if (previous != null) {
            members.TryRemove(pair.Id,out _); previous.Log.Dispose(); previous.Stop.Dispose();
        }
        var run = ResourceNames.NewId();
        var path = files.Resolve(logs, pair.Id, run) ?? throw new InvalidDataException(pair.Id);
        var log = new RunLog(files, path, Settings.LogBufferCharacters,run,Changed);
        var stop = new CancellationTokenSource();
        var loop = Entry(pair, log);
        if (repair) loop.RequestRepair();
        log.StartSession(requested);
        onRunner?.Invoke(log,loop);
        var running = Task.Run(async () => { DiagnosticLog.PairLog.Value = log; try { await loop.RunAsync(stop.Token); } finally { log.FinishSession(); } });
        members[pair.Id] = new(log,stop,loop,running);
        Changed();
        _ = running.ContinueWith(task => { log.End(); lastRepairs.TryRemove(pair.Id,out _); Changed(); },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    private async Task Cancel(string id, string reason = RunHistory.Completed)
    {
        if (!members.TryRemove(id, out var member)) return;
        member.Log.StopReason = reason;
        try { await member.Stop.CancelAsync(); await member.Running; }
        catch (OperationCanceledException) when (member.Stop.IsCancellationRequested) { }
        finally {
            lastRepairs.TryRemove(id,out _);
            member.Log.Dispose(); member.Stop.Dispose();
        }
    }
    private void ActionStage(string id, TextKey key, string? priorRun = null)
    {
        var line = LogLine.Of(nameof(RunEventKind.Stage), key.ToString(), "", "", LogLine.EndedOutcome);
        if (members.TryGetValue(id, out var member)) { member.Log.Line(line); return; }
        var run = priorRun ?? ResourceNames.NewId();
        using var log = new RunLog(files, files.Resolve(logs, id, run)!, Settings.LogBufferCharacters, run, Changed);
        log.Line(line);
    }
    internal (PairStatus? Status,RunLog? Log,PairActivityInfo? Activity) LivePair(string id) =>
        members.TryGetValue(id,out var m) && !m.Stop.IsCancellationRequested && !m.Running.IsCompleted ? (m.Loop.Status,m.Log,m.Loop.Activity) : default;
    internal PairStatus? Progress(string id) => members.TryGetValue(id,out var m) && !m.Running.IsCompleted ? m.Loop.Status : null;
    internal async Task<(SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> History(string id,CancellationToken ct) {
        if (!lastRepairs.TryGetValue(id,out var prior)) {
            prior = await files.History(logs,id,Settings.LogReadBufferBytes,ct);
            if (prior.Complete) lastRepairs.TryAdd(id,prior);
        }
        var live = CurrentLog(id)?.Snapshot.Last;
        if (live != null && (prior.Latest == null || live.EndTime >= prior.Latest.EndTime)) prior.Latest = live;
        if (Progress(id)?.LastRepairEnd is {} at && (prior.Success == null || at>prior.Success)) prior.Success = at;
        return prior;
    }
    private Member Active(PairDef pair) => members.TryGetValue(pair.Id,out var member) && !member.Running.IsCompleted ? member :
        throw new InvalidDataException(pair.LastError ?? Text.Get(TextKey.PairNotSyncing,(TextArg.Pair,pair.Id)));
    internal RunLog? CurrentLog(string id) => members.TryGetValue(id,out var m) && !m.Running.IsCompleted ? m.Log : null;
    internal async Task<Wake> Watch(Watch input,CancellationToken ct) {
        if (input.Generation < 0 || (input.Pair == null) != (input.Log == null) || input.Pair == null && (input.Position != null || input.FollowActivity == false) || input.Position < 0) throw new ArgumentException(nameof(input));
        while (true) {
            Task wait; long now,status;
            lock(changes) { now = generation; status = lastStatusChange; wait = (wake ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task; }
            var log = input.Pair == null ? null : CurrentLog(input.Pair);
            // A recovering request (no position) needs the same close proof once its writer retires.
            if (input.Pair is {} pair && input.Log is {} id && log?.Id != id) {
                // Pause appends its final stage after removing the member, while it still owns Gate.
                await Gate.WaitAsync(ct);
                try {
                    log=CurrentLog(pair);
                    if (log?.Id!=id) {
                        var result=await Lines(new(pair,id,ShowFiles:true,Older:new()),ct);
                        var page=result.Value as LinePage;
                        var last=page?.Items.FirstOrDefault()?.Event;
                        bool closed=result.IsOk() && last is {} evt && (evt.Kind==RunEventKind.Stage && evt.What==nameof(TextKey.StagePaused) ||
                            RunHistory.Read(evt) is { Kind:RunHistory.AutoSync, Outcome:not RunHistory.Running });
                        // A retired ID never writes again, so a failed proof is final. A recovering request already holds the unavailable
                        // answer; it gets an available reply with no position, the terminal fact its followers end on.
                        return new(now,closed ? page!.Position : null,closed || !input.Position.HasValue) { Closed=closed,Fault=closed ? null : result.IsOk() ? ApiResult.Unreadable : result.Status,LastStatusChange=status };
                    }
                } finally { Gate.Release(); }
            }
            var tail = log?.Id == input.Log ? log?.Snapshot : null;
            // The client keeps its consumed read cursor separately while the writer is unavailable.
            long? position = tail?.Available == true ? tail.Value.Position : null;
            if (position != input.Position || input.FollowActivity != false && now != input.Generation) {
                var reply = new Wake(now,position,position.HasValue) {LastStatusChange=status,Fault=tail is {Available:false}?ApiResult.Unreadable:null};
                if (input.FollowActivity != true || now == input.Generation || status > input.Generation) return reply;
                var live = new Dictionary<string,PairLiveStatus>();
                foreach (var member in members) {
                    var (state,_,activity)=LivePair(member.Key);
                    if (state!=null) live.Add(member.Key,new(state.Phase.ToString(),state.ObservationAttached,activity));
                }
                return reply with {LivePairs=live};
            }
            await wait.WaitAsync(ct);
        }
    }
    internal async IAsyncEnumerable<(string,RunInfo)> Runs(RunList input,[EnumeratorCancellation]CancellationToken ct) {
        await Task.CompletedTask;
        IEnumerable<RunInfo> Window(){
            RunInfo? previous=null;
            // Filesystems may truncate the last write to a whole second.
            var cutoff=input.Since is {} since ? DateTimeOffset.FromUnixTimeSeconds(since.ToUnixTimeSeconds()) : (DateTimeOffset?)null;
            foreach(var (id,file) in files.Retained(logs,input.Pair)) {
                ct.ThrowIfCancellationRequested();var current=CurrentLog(input.Pair);bool active=current?.Id==id;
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
    internal async Task<ApiResult> Lines(RunLines input,CancellationToken ct) {
        if (!Guid.TryParseExact(input.Log,ResourceNames.IdFormat,out _) || input.After < 0 || input.End < input.After || input.Until < input.Since ||
            input.Older != null && (input.After != 0 || input.Older.Before < 0)) return new(ApiResult.Invalid);
        var path = files.Resolve(logs,input.Pair,input.Log); if (path == null) return new(ApiResult.Invalid);
        try {
            var log = CurrentLog(input.Pair); var snapshot = (log?.Id == input.Log ? log : null)?.Snapshot;
            if (snapshot is { Available:false }) return new(ApiResult.Unreadable);
            long end = snapshot?.Position ?? new FileInfo(path).Length;
            bool older=input.Older!=null;
            if (input.End>end) return new(ApiResult.Unreadable);
            if (input.Older?.Before>(input.End??end)) return new(ApiResult.Invalid);
            end=Math.Min(end,input.End??end);
            if (input.After>end) return new(ApiResult.Invalid);
            var items = new List<LogLineInfo>(); long from=older ? input.Older!.Before??end : input.After, position=from;
            DateTimeOffset? previous = null;
            LinePage Page(bool more) => older ? new(items,end,null,previous,end,new(more ? position : null)) : new(items,position,more ? position : null,previous,more ? end : null);
            var bytes = ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Unrepresentable,new LinePage([],long.MaxValue,long.MaxValue,input.Since.HasValue ? DateTimeOffset.MaxValue : null,long.MaxValue,older ? new(long.MaxValue) : null))).Length;
            var records=older ? files.Backward(path,from,Settings.LogReadBufferBytes,ct) : files.Positioned(path,from,end,Settings.LogReadBufferBytes,ct,bounded:true);
            int scanned=0; var status=ApiResult.Ok;
            await foreach (var record in records) {
                var (text,valid,next)=record;
                if(record.Oversized){if(!older)return new(ApiResult.Unrepresentable,Page(false));status=ApiResult.Unrepresentable;}
                if(older && !valid && next==from) { if(input.Older!.Before.HasValue || input.End.HasValue) return new(ApiResult.Invalid); continue; }
                if (!valid || text != null) {
                    if (!valid || !RunEvent.TryParseStored(text,out var at,out var evt)) {
                        if(!older) return new(ApiResult.Malformed,Page(false));
                        status=ApiResult.Malformed;
                    } else {
                        if (at < input.Since) { if (previous == null || at > previous) previous = at; }
                        RunHistory? run;
                        try {run=input.RunWindow || older ? RunHistory.Read(evt) : null;}
                        catch(Exception e) when(e is FormatException or JsonException){return new(ApiResult.Malformed,Page(false));}
                        bool open=run?.Outcome==RunHistory.Running && log?.Id==input.Log && log.IsOpen(run);
                        if ((run?.InWindow(at,input.Since,input.Until,open) ?? !(at < input.Since || at >= input.Until)) && (input.ShowFiles || evt.Kind != RunEventKind.Effect) && (input.Scope?.Matches(evt.Path) ?? true)) {
                            var row = new LogLineInfo(at,evt,older ? position : next,open,older ? next : position); var size=JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length+1;
                            if (bytes+size>PipeFrame.MaximumPayload) {
                                if(position!=from && size<=PipeFrame.MaximumPayload)return new(status,Page(true));
                                if(!older)return new(ApiResult.Unrepresentable,Page(false));
                                status=ApiResult.Unrepresentable;
                            } else {items.Add(row);bytes+=size;}
                        }
                    }
                }
                position = next;
                if (older && (++scanned==Settings.StoragePageSize || input.Older!.Search && from-position>=Settings.LogReadBufferBytes)) break;
            }
            return new(status,Page(older ? position>0 : position<end && position>from));
        } catch (Exception e) when (e is JsonException or FormatException) { return new(ApiResult.Malformed); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(ApiResult.Missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(ApiResult.Unreadable); }
    }
}
