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
        if (stopped) return;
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
            var tail = log?.Id == input.Log ? log?.Snapshot : null;
            // The client keeps its consumed read cursor separately while the writer is unavailable.
            long? position = tail?.Available == true ? tail.Value.Position : null;
            if (position != input.Position || input.FollowActivity != false && now != input.Generation) {
                var reply = new Wake(now,position,position.HasValue) {LastStatusChange=status};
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
    internal async Task<ApiResult> Lines(RunLines input,CancellationToken ct) {
        if (!Guid.TryParseExact(input.Log,ResourceNames.IdFormat,out _) || input.After < 0 || input.End < input.After || input.Until < input.Since) return new(ApiResult.Invalid);
        var path = files.Resolve(logs,input.Pair,input.Log); if (path == null) return new(ApiResult.Invalid);
        try {
            var log = CurrentLog(input.Pair); var end = log?.Id == input.Log ? log.Snapshot.Position : new FileInfo(path).Length;
            if (log?.Id == input.Log && !log.Snapshot.Available) return new(ApiResult.Unreadable);
            if (input.End.HasValue) end = Math.Min(end,input.End.Value);
            if (input.After>end) return new(ApiResult.Invalid);
            var items = new List<LogLineInfo>(); var position = input.After;
            DateTimeOffset? previous = null;
            var bytes = ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new LinePage([],long.MaxValue,long.MaxValue,input.Since.HasValue ? DateTimeOffset.MaxValue : null,long.MaxValue))).Length;
            await foreach (var (text,valid,next) in files.Positioned(path,input.After,end,Settings.LogReadBufferBytes,ct)) {
                if (!valid || text != null) {
                    if (!valid || !RunEvent.TryParseStored(text,out var at,out var evt)) return new(ApiResult.Malformed,new LinePage(items,position,null,previous));
                    if (at < input.Since) { if (previous == null || at > previous) previous = at; }
                    var run = input.RunWindow ? RunHistory.Read(evt) : null;
                    if ((run?.InWindow(at,input.Since,input.Until,run.Outcome==RunHistory.Running && log?.Id==input.Log && log.IsOpen(run)) ?? !(at < input.Since || at >= input.Until)) && (input.ShowFiles || evt.Kind != RunEventKind.Effect) && (input.Scope?.Matches(evt.Path) ?? true)) {
                        var row = new LogLineInfo(at,evt); bytes += JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length+1;
                        if (bytes>PipeFrame.MaximumPayload) return position == input.After ? new(ApiResult.Unrepresentable) : new(ApiResult.Ok,new LinePage(items,position,position,previous,end));
                        items.Add(row);
                    }
                }
                position = next;
            }
            return new(ApiResult.Ok,new LinePage(items,position,position<end && position>input.After ? position : null,previous));
        } catch (Exception e) when (e is JsonException or FormatException) { return new(ApiResult.Malformed); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(ApiResult.Missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(ApiResult.Unreadable); }
    }
}
